using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using DotNetVariableDumper.Models;
using Microsoft.Diagnostics.Runtime;

namespace DotNetVariableDumper.Services;

/// <summary>
/// Live mode: reads field values from a running process or a memory dump with ClrMD.
/// <para>
/// Each dump opens its own connection and closes it when done. A live process is therefore
/// frozen only while it is being read, and every dump shows current values.
/// </para>
/// </summary>
public sealed class LiveVariableDumper : IVariableDumper
{
    private Func<DataTarget>? _open;

    // Holding the process open also stops Windows from giving its PID to another process.
    private Process? _process;

    public DumpMode Mode => DumpMode.Live;

    public bool IsLoaded => _open is not null;

    public string? TargetDescription { get; private set; }

    /// <summary>Checks that a process can be read, then selects it.</summary>
    public async Task AttachAsync(int processId)
    {
        // Suspending ourselves would deadlock.
        if (processId == Environment.ProcessId)
            throw new DumperException("The dumper cannot attach to itself.");

        var (process, description) = await Task.Run(() =>
        {
            Process candidate;
            try
            {
                candidate = Process.GetProcessById(processId);
            }
            catch (ArgumentException ex)
            {
                throw new DumperException($"There is no running process with PID {processId}.", ex);
            }

            try
            {
                CheckBitness(candidate);
                string runtime = Probe(() => DataTarget.AttachToProcess(processId, suspend: false));
                return (candidate, $"{candidate.ProcessName} (PID {processId}, {runtime})");
            }
            catch (Exception ex)
            {
                candidate.Dispose();
                throw Explain(ex, $"PID {processId}");
            }
        });

        Unload();
        _process = process;
        _open = () => DataTarget.AttachToProcess(processId, suspend: true);
        TargetDescription = description;
    }

    /// <summary>Checks that a memory dump can be read, then selects it.</summary>
    public async Task OpenDumpFileAsync(string path)
    {
        string runtime = await Task.Run(() =>
        {
            try
            {
                return Probe(() => DataTarget.LoadDump(path));
            }
            catch (Exception ex)
            {
                throw Explain(ex, Path.GetFileName(path));
            }
        });

        Unload();
        _open = () => DataTarget.LoadDump(path);
        TargetDescription = $"{Path.GetFileName(path)} ({runtime})";
    }

    public void Unload()
    {
        _process?.Dispose();
        _process = null;
        _open = null;
        TargetDescription = null;
    }

    public void Dispose() => Unload();

    public Task<DumpResult> DumpAsync(
        DumpOptions options, IProgress<DumpProgress>? progress, CancellationToken cancellationToken)
    {
        if (_open is not { } open || TargetDescription is not { } description)
            throw new InvalidOperationException("No process or dump file is loaded.");

        var process = _process;
        return Task.Run(() =>
        {
            try
            {
                if (process is { HasExited: true })
                    throw new DumperException("The process has exited.");

                progress?.Report(new DumpProgress("Connecting to target..."));

                // Disposing the DataTarget resumes the process, whatever happens in between.
                using var target = open();
                return new DumpSession(target, canEdit: process is not null, description, options, progress, cancellationToken).Run();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw Explain(ex, description);
            }
        }, cancellationToken);
    }

    /// <summary>Writes a new value into the running process, which is paused for the moment it takes.</summary>
    public async Task SetValueAsync(FieldEntry entry, string text, bool force = false)
    {
        if (entry.Edit is not { } edit || _process is not { } process || _open is not { } open)
            throw new DumperException("This field cannot be edited.");

        string description = TargetDescription ?? "the process";
        object value = await Task.Run(() =>
        {
            try
            {
                if (process.HasExited)
                    throw new DumperException("The process has exited.");
                using var target = open();
                return LiveFieldEditor.Write(target, process, entry, text, force);
            }
            catch (Exception ex)
            {
                throw Explain(ex, description);
            }
        });
        entry.Value = ValueParser.Format(value, edit);
    }

    /// <summary>Opens the target once to prove it works. Returns the CLR version.</summary>
    private static string Probe(Func<DataTarget> open)
    {
        using var target = open();
        if (target.ClrVersions.Length == 0)
            throw new DumperException("No .NET runtime was found in the target. Is it a .NET program that has finished starting?");

        // Creating the runtime loads the DAC, the part most likely to fail.
        using var runtime = target.ClrVersions[0].CreateRuntime();
        return DescribeRuntime(target.ClrVersions[0]);
    }

    internal static string DescribeRuntime(ClrInfo info) =>
        $"{(info.Flavor == ClrFlavor.Desktop ? ".NET Framework CLR" : ".NET")} {info.Version}";

    private static void CheckBitness(Process process)
    {
        bool targetIs32Bit = ProcessScanner.Is32Bit(process);
        if (targetIs32Bit && Environment.Is64BitProcess)
        {
            throw new DumperException(
                "The target is a 32-bit process and this is the 64-bit build of the dumper. " +
                "Use a build published for win-x86 (see the README).");
        }

        if (!targetIs32Bit && !Environment.Is64BitProcess)
            throw new DumperException("The target is a 64-bit process. Use the 64-bit build of the dumper.");
    }

    /// <summary>Turns low-level failures into messages that say what to do next.</summary>
    private static DumperException Explain(Exception ex, string target) => ex switch
    {
        DumperException known => known,
        Win32Exception { NativeErrorCode: 5 } or UnauthorizedAccessException => new DumperException(
            $"Access to {target} was denied. If it runs as administrator or as another user, " +
            "run the dumper as administrator.", ex),
        _ => new DumperException($"Could not read {target}.\n\n{ex.Message}", ex),
    };

    /// <summary>State for a single dump, so the outer class stays free of half-finished data.</summary>
    private sealed class DumpSession(
        DataTarget target, bool canEdit, string description, DumpOptions options,
        IProgress<DumpProgress>? progress, CancellationToken cancellationToken)
    {
        private readonly List<FieldEntry> _entries = [];
        private readonly List<string> _warnings = [];

        // Statics whose storage ClrMD could not locate. Summarized in one warning.
        private int _unavailableStatics;

        public DumpResult Run()
        {
            if (target.ClrVersions.Length == 0)
                throw new DumperException("No .NET runtime was found in the target.");

            // A process can host more than one CLR, for example .NET Framework 2.0 next to 4.x.
            foreach (var info in target.ClrVersions)
            {
                using var runtime = info.CreateRuntime();
                DumpRuntime(runtime);
            }

            if (_unavailableStatics > 0)
            {
                _warnings.Add(
                    $"Static fields marked <unavailable>: {_unavailableStatics:N0}. ClrMD could not locate their storage. " +
                    "This is expected for generic and [ThreadStatic] statics on runtimes older than .NET 9.");
            }

            return new DumpResult
            {
                Target = description,
                Mode = DumpMode.Live,
                Runtime = string.Join(", ", target.ClrVersions.Select(DescribeRuntime)),
                Entries = _entries,
                Warnings = _warnings,
            };
        }

        private void DumpRuntime(ClrRuntime runtime)
        {
            var seenTypes = new HashSet<ulong>();
            foreach (var domain in runtime.AppDomains)
            {
                var modules = domain.Modules.Where(m => IsWanted(m.Name)).ToList();
                for (int i = 0; i < modules.Count; i++)
                {
                    var module = modules[i];
                    progress?.Report(new DumpProgress(
                        $"Reading statics from {ModuleName(module)}", i * 100 / modules.Count));

                    foreach (var (methodTable, _) in module.EnumerateTypeDefToMethodTableMap())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        seenTypes.Add(methodTable);

                        // The type list holds only open definitions such as Cache<T>. Those have no
                        // statics of their own; the heap walk finds the closed versions.
                        if (runtime.GetTypeByMethodTable(methodTable) is { } type && !IsGeneric(type))
                            DumpStatics(type, domain);
                    }
                }
            }

            if (options.IncludeInstanceFields)
                WalkHeap(runtime, seenTypes);
        }

        private void DumpStatics(ClrType type, ClrAppDomain domain)
        {
            foreach (var field in type.StaticFields)
            {
                // Constants have no storage at runtime. Static mode reports them.
                if (field.Attributes.HasFlag(FieldAttributes.Literal))
                    continue;

                AddEntry(type, field, $"Static field ({domain.Name ?? "AppDomain"})", () => ReadStatic(type, field, domain),
                    CreateTarget(LiveStorage.Static, type, field) with { AppDomain = domain.Address });
            }

            foreach (var field in type.ThreadStaticFields)
            {
                bool found = false;
                foreach (var thread in domain.Runtime.Threads.Where(t => t.IsAlive))
                {
                    // Only threads that have touched the field have a copy of it.
                    if (IsInitialized(field, thread))
                    {
                        found = true;
                        AddEntry(type, field, $"Thread static (thread {thread.ManagedThreadId})",
                            () => LiveValueReader.Format(
                                new ThreadStaticFieldReader(field, thread), field.Type, field.ElementType),
                            CreateTarget(LiveStorage.ThreadStatic, type, field)
                                with { ManagedThreadId = thread.ManagedThreadId });
                    }
                }

                if (!found)
                    AddEntry(type, field, "Thread static", () => DescribeMissing(HasOldStaticLayout(domain.Runtime)));
            }
        }

        /// <summary>
        /// Reads one static field, checking first that it can be read at all.
        /// <para>
        /// Since .NET 9 (and so in .NET 10) static storage is allocated only when the type is first
        /// used. Reading too early would give a believable zero, so report a status instead.
        /// </para>
        /// </summary>
        private string ReadStatic(ClrType type, ClrStaticField field, ClrAppDomain domain)
        {
            // On older runtimes ClrMD calls every generic static uninitialized, even when it is not.
            if (!field.IsInitialized(domain))
                return DescribeMissing(unavailable: IsGeneric(type) && HasOldStaticLayout(domain.Runtime));

            if (field.GetAddress(domain) == 0)
                return DescribeMissing(unavailable: true);

            return LiveValueReader.Format(new StaticFieldReader(field, domain), field.Type, field.ElementType);
        }

        private string DescribeMissing(bool unavailable)
        {
            if (!unavailable)
                return "<not initialized>";

            _unavailableStatics++;
            return "<unavailable>";
        }

        private static bool IsGeneric(ClrType type) => type.EnumerateGenericParameters().Any();

        /// <summary>True before .NET 9, where ClrMD cannot find generic and thread-static storage.</summary>
        private static bool HasOldStaticLayout(ClrRuntime runtime) =>
            runtime.ClrInfo.Flavor == ClrFlavor.Desktop || runtime.ClrInfo.Version.Major < 9;

        private static bool IsInitialized(ClrThreadStaticField field, ClrThread thread)
        {
            try
            {
                return field.IsInitialized(thread) && field.GetAddress(thread) != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Follows references from the GC roots (statics, stacks, handles) and reports the fields of
        /// each reachable object. Unlike a linear heap scan this skips garbage waiting to be collected.
        /// </summary>
        private void WalkHeap(ClrRuntime runtime, HashSet<ulong> seenTypes)
        {
            var heap = runtime.Heap;
            if (!heap.CanWalkHeap)
            {
                _warnings.Add("The heap cannot be walked right now (a garbage collection was probably running). " +
                              "Instance fields were skipped; dump again to retry.");
                return;
            }

            var visited = new HashSet<ulong>();
            var queue = new Queue<ClrObject>();
            var countByType = new Dictionary<ulong, int>();
            bool typeLimitHit = false;

            void Enqueue(ClrObject obj)
            {
                if (!obj.IsNull && obj.IsValid && visited.Count < options.MaxObjectsVisited && visited.Add(obj.Address))
                    queue.Enqueue(obj);
            }

            progress?.Report(new DumpProgress("Finding GC roots..."));
            foreach (var root in heap.EnumerateRoots())
            {
                cancellationToken.ThrowIfCancellationRequested();
                Enqueue(root.Object);
            }

            for (int processed = 0; queue.TryDequeue(out var obj); processed++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (processed % 20_000 == 0)
                    progress?.Report(new DumpProgress($"Walking objects: {processed:N0} visited"));

                var type = obj.Type!;
                if (!type.IsArray && !type.IsString && !type.IsFree && !type.IsEnum && IsWanted(type.Module?.Name))
                {
                    // Closed generics such as Cache<int> are not in the module's type list.
                    // Each has its own statics, so read them the first time one turns up.
                    if (seenTypes.Add(type.MethodTable))
                    {
                        foreach (var domain in runtime.AppDomains.Where(d => type.Module is { } m && d.Modules.Contains(m)))
                            DumpStatics(type, domain);
                    }

                    int count = countByType.GetValueOrDefault(type.MethodTable);
                    if (count < options.MaxInstancesPerType)
                    {
                        countByType[type.MethodTable] = count + 1;
                        DumpInstance(obj, type, "Instance");
                    }
                    else
                    {
                        typeLimitHit = true;
                    }
                }

                foreach (var reference in obj.EnumerateReferences())
                    Enqueue(reference);
            }

            // ClrMD does not see every local variable on the .NET Framework, so an object that is only
            // held by a running method would be missing. Scan the heap for leftovers and label them,
            // because some may really be garbage.
            if (runtime.ClrInfo.Flavor == ClrFlavor.Desktop)
            {
                progress?.Report(new DumpProgress("Scanning the heap..."));
                foreach (var obj in heap.EnumerateObjects().Take(options.MaxObjectsVisited))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (obj.Type is not { IsArray: false, IsString: false, IsFree: false, IsEnum: false } type ||
                        !IsWanted(type.Module?.Name) || visited.Contains(obj.Address))
                    {
                        continue;
                    }

                    int count = countByType.GetValueOrDefault(type.MethodTable);
                    typeLimitHit |= count >= options.MaxInstancesPerType;
                    if (count < options.MaxInstancesPerType)
                    {
                        countByType[type.MethodTable] = count + 1;
                        DumpInstance(obj, type, "Unreferenced instance");
                    }
                }
            }

            if (typeLimitHit)
                _warnings.Add($"Only the first {options.MaxInstancesPerType:N0} objects of each type are listed.");
            if (visited.Count >= options.MaxObjectsVisited)
                _warnings.Add($"The object walk stopped after {options.MaxObjectsVisited:N0} objects.");
        }

        private void DumpInstance(ClrObject obj, ClrType type, string label)
        {
            foreach (var field in type.Fields)
            {
                // A user's Form inherits hundreds of framework fields. Hide those too.
                var declaringType = field.ContainingType ?? type;
                if (!IsWanted(declaringType.Module?.Name))
                    continue;

                AddEntry(declaringType, field, $"{label} {type.Name} @ 0x{obj.Address:X}",
                    () => LiveValueReader.Format(
                        new InstanceFieldReader(field, obj.Address, interior: false), field.Type, field.ElementType),
                    CreateTarget(LiveStorage.Instance, type, field) with { ObjectAddress = obj.Address });
            }
        }

        private void AddEntry(ClrType type, ClrField field, string source, Func<string> read,
            LiveEditTarget? editTarget = null)
        {
            string value;
            try
            {
                value = read();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                value = $"<error: {ex.Message}>";
            }

            _entries.Add(new FieldEntry
            {
                Module = ModuleName(type.Module),
                DeclaringType = type.Name ?? "?",
                FieldName = field.Name ?? "?",
                FieldType = field.Type?.Name ?? field.ElementType.ToString(),
                Kind = GetKind(field),
                Value = value,
                Source = source,
                Edit = canEdit && editTarget is not null ? CreateEdit(field, value, editTarget) : null,
            });
        }

        private static LiveEditTarget CreateTarget(LiveStorage storage, ClrType type, ClrField field) =>
            new(storage, type.Heap.Runtime.ClrInfo.Version, type.MethodTable, field.Name ?? "", field.Offset, field.Token);

        private static EditInfo? CreateEdit(ClrField field, string value, LiveEditTarget editTarget)
        {
            // Statuses such as <not initialized> have nothing to overwrite, and neither does a null string.
            if (value.StartsWith('<'))
                return null;

            var kind = GetKind(field);
            IReadOnlyList<(string, object?)>? members = null;
            if (kind == FieldKind.Enum && field.Type is { } type)
            {
                var info = type.AsEnum();
                kind = GetKind(info.ElementType);
                members = info.EnumerateValues().Select(v => (v.Name, v.Value)).ToList();
            }

            if (kind is FieldKind.Enum or FieldKind.Array or FieldKind.Other ||
                kind == FieldKind.String && (value is "null" or "\"\"" || value.Length > LiveValueReader.MaxStringLength))
            {
                return null;
            }

            string? note = kind == FieldKind.String
                ? "The new text must have the same length. Any other variable that shares this string changes too."
                : field.Attributes.HasFlag(FieldAttributes.InitOnly)
                    ? "This field is readonly. Code that is already compiled may keep using the old value."
                    : null;
            return new EditInfo(kind, editTarget) { EnumMembers = members, Note = note };
        }

        private bool IsWanted(string? modulePath) =>
            options.IncludeFrameworkTypes || !FrameworkFilter.IsFramework(modulePath);

        private static string ModuleName(ClrModule? module) =>
            module?.Name is { Length: > 0 } name ? Path.GetFileName(name) : "<dynamic module>";

        private static FieldKind GetKind(ClrField field) => field.Type switch
        {
            { IsString: true } => FieldKind.String,
            { IsEnum: true } => FieldKind.Enum,
            { IsArray: true } => FieldKind.Array,
            { Name: "System.Decimal" } => FieldKind.Decimal,
            _ => GetKind(field.ElementType),
        };

        private static FieldKind GetKind(ClrElementType elementType) => elementType switch
        {
            ClrElementType.Boolean => FieldKind.Bool,
            ClrElementType.Char => FieldKind.Char,
            ClrElementType.String => FieldKind.String,
            ClrElementType.Int8 => FieldKind.SByte,
            ClrElementType.UInt8 => FieldKind.Byte,
            ClrElementType.Int16 => FieldKind.Short,
            ClrElementType.UInt16 => FieldKind.UShort,
            ClrElementType.Int32 => FieldKind.Int,
            ClrElementType.UInt32 => FieldKind.UInt,
            ClrElementType.Int64 => FieldKind.Long,
            ClrElementType.UInt64 => FieldKind.ULong,
            ClrElementType.NativeInt => FieldKind.NInt,
            ClrElementType.NativeUInt => FieldKind.NUInt,
            ClrElementType.Float => FieldKind.Float,
            ClrElementType.Double => FieldKind.Double,
            ClrElementType.Array or ClrElementType.SZArray => FieldKind.Array,
            _ => FieldKind.Other,
        };
    }
}
