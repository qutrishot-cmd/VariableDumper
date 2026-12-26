using AsmResolver;
using AsmResolver.DotNet;
using DotNetVariableDumper.Models;

namespace DotNetVariableDumper.Services;

/// <summary>
/// Static mode: reads field information from a DLL/EXE on disk with AsmResolver.
/// The target assembly is only parsed. None of its code is ever loaded or run.
/// </summary>
public sealed class StaticVariableDumper : IVariableDumper
{
    public const string SourceConstant = "Constant table";
    public const string SourceDecimal = "DecimalConstant attribute";
    public const string SourceFieldRva = "FieldRva data";
    public const string SourceCctor = "inferred from .cctor";
    public const string SourceCctorConditional = "inferred from .cctor (conditional)";
    public const string SourceMetadata = "Metadata only";

    private ModuleDefinition? _module;
    private string? _path;

    public DumpMode Mode => DumpMode.Static;

    public bool IsLoaded => _module is not null;

    /// <summary>True when values were edited but not saved to a file yet.</summary>
    public bool HasUnsavedChanges { get; private set; }

    public string? FilePath => _path;

    public string? TargetDescription => _path is null ? null : Path.GetFileName(_path);

    /// <summary>Parses the file header and metadata. Throws <see cref="DumperException"/> if it is not a .NET file.</summary>
    public async Task LoadAsync(string path)
    {
        var module = await Task.Run(() =>
        {
            try
            {
                return ModuleDefinition.FromFile(path);
            }
            catch (BadImageFormatException ex)
            {
                throw new DumperException(DescribeNonManagedFile(path), ex);
            }
        });

        _module = module;
        _path = path;
        HasUnsavedChanges = false;
    }

    public void Unload() => (_module, _path, HasUnsavedChanges) = (null, null, false);

    /// <summary>Changes the value in memory. <see cref="SaveAsync"/> writes it to a file.</summary>
    public Task SetValueAsync(FieldEntry entry, string text, bool force = false)
    {
        if (entry.Edit is not { } edit)
            throw new DumperException("This field cannot be edited.");

        object value = ValueParser.Parse(text, edit);
        entry.Edit = StaticFieldEditor.Apply(edit, value);
        entry.Value = ValueParser.Format(value, edit);
        if (!entry.IsConstant)
        {
            entry.IsInferred = true;
            if (entry.Source == SourceMetadata)
                entry.Source = SourceCctor;
        }

        HasUnsavedChanges = true;
        return Task.CompletedTask;
    }

    /// <summary>Writes the edited assembly to a new file. The original is never replaced.</summary>
    public async Task SaveAsync(string path)
    {
        if (_module is not { } module || _path is not { } original)
            throw new InvalidOperationException("No assembly is loaded.");
        if (Path.GetFullPath(path).Equals(Path.GetFullPath(original), StringComparison.OrdinalIgnoreCase))
            throw new DumperException("Choose a different name or folder. The original file is kept as a backup.");

        await Task.Run(() =>
        {
            // Build in memory first, so a failure cannot leave half a file behind.
            using var buffer = new MemoryStream();
            try
            {
                module.Write(buffer);
            }
            catch (Exception ex)
            {
                throw new DumperException($"The edited assembly could not be built.\n\n{ex.Message}", ex);
            }

            File.WriteAllBytes(path, buffer.ToArray());
        });
        HasUnsavedChanges = false;
    }

    public void Dispose() => Unload();

    public Task<DumpResult> DumpAsync(
        DumpOptions options, IProgress<DumpProgress>? progress, CancellationToken cancellationToken)
    {
        if (_module is not { } module || _path is not { } path)
            throw new InvalidOperationException("No assembly is loaded.");

        return Task.Run(() => Dump(module, path, progress, cancellationToken), cancellationToken);
    }

    private static DumpResult Dump(
        ModuleDefinition module, string path, IProgress<DumpProgress>? progress, CancellationToken cancellationToken)
    {
        string moduleName = Path.GetFileName(path);
        var entries = new List<FieldEntry>();
        var warnings = new List<string>();
        var types = module.GetAllTypes().ToList();

        for (int i = 0; i < types.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i % 200 == 0)
                progress?.Report(new DumpProgress($"Reading type {i + 1:N0} of {types.Count:N0}", i * 100 / types.Count));

            var type = types[i];
            if (type.Fields.Count == 0)
                continue;

            // Damaged or obfuscated IL in one type should not lose the rest of the assembly.
            IReadOnlyDictionary<FieldDefinition, InferredValue> inferred;
            try
            {
                inferred = CctorAnalyzer.Analyze(type);
            }
            catch (Exception ex)
            {
                inferred = new Dictionary<FieldDefinition, InferredValue>();
                warnings.Add($"{type.FullName}: static constructor could not be analyzed ({ex.Message})");
            }

            foreach (var field in type.Fields)
            {
                // Every enum has a hidden instance field that holds its number. It is only noise here.
                if (type.IsEnum && !field.IsStatic)
                    continue;

                try
                {
                    entries.Add(ReadField(moduleName, type, field, inferred));
                }
                catch (Exception ex)
                {
                    entries.Add(CreateEntry(moduleName, type, field, $"<error: {ex.Message}>", SourceMetadata));
                    warnings.Add($"{type.FullName}.{field.Name}: {ex.Message}");
                }
            }
        }

        return new DumpResult
        {
            Target = path,
            Mode = DumpMode.Static,
            Runtime = module.OriginalTargetRuntime.ToString() ?? "",
            Entries = entries,
            Warnings = warnings,
        };
    }

    private static FieldEntry ReadField(
        string moduleName, TypeDefinition type, FieldDefinition field,
        IReadOnlyDictionary<FieldDefinition, InferredValue> inferred)
    {
        var signature = field.Signature?.FieldType;

        // 1. const fields: the compiler stores the value in the Constant table.
        if (field.Constant is { } constant)
        {
            string value = StaticValueFormatter.Format(constant.InterpretData(), signature);
            return CreateEntry(moduleName, type, field, value, SourceConstant)
                with { IsConstant = true, Edit = StaticFieldEditor.ForConstant(field) };
        }

        if (StaticValueFormatter.ReadDecimalConstant(field) is { } number)
        {
            return CreateEntry(moduleName, type, field, ValueFormatter.Format(number), SourceDecimal)
                with { IsConstant = true };
        }

        // 2. Fields mapped straight onto bytes in the file (array and span initializers, for example).
        if (field.HasFieldRva)
        {
            byte[]? data = StaticValueFormatter.ReadInitialData(field);
            string value = data is null ? "<data could not be read>" : ValueFormatter.Hex(data);
            return CreateEntry(moduleName, type, field, value, SourceFieldRva);
        }

        if (!field.IsStatic)
            return CreateEntry(moduleName, type, field, "<instance field>", SourceMetadata);

        // 3. Other statics: look at what the static constructor stores.
        if (inferred.TryGetValue(field, out var result))
        {
            string source = result.IsConditional ? SourceCctorConditional : SourceCctor;
            return result.Text is { } text
                ? CreateEntry(moduleName, type, field, text, source)
                    with { IsInferred = true, Edit = StaticFieldEditor.ForInferred(field, result) }
                : CreateEntry(moduleName, type, field, "<computed at runtime>", SourceMetadata);
        }

        return CreateEntry(moduleName, type, field, "<no initial value found>", SourceMetadata)
            with { Edit = StaticFieldEditor.ForUnassigned(field) };
    }

    private static FieldEntry CreateEntry(
        string moduleName, TypeDefinition type, FieldDefinition field, string value, string source) => new()
    {
        Module = moduleName,
        DeclaringType = type.FullName,
        FieldName = field.Name?.ToString() ?? "<unnamed>",
        FieldType = field.Signature?.FieldType.FullName ?? "?",
        Kind = StaticValueFormatter.GetKind(field.Signature?.FieldType),
        Value = value,
        Source = source,
    };

    /// <summary>
    /// Modern .NET builds produce a small native App.exe next to the real App.dll.
    /// Opening the exe is an easy mistake, so point at the right file.
    /// </summary>
    private static string DescribeNonManagedFile(string path)
    {
        string message = $"'{Path.GetFileName(path)}' is not a .NET assembly, or its metadata is damaged.";
        string sibling = Path.ChangeExtension(path, ".dll");
        if (!sibling.Equals(path, StringComparison.OrdinalIgnoreCase) && File.Exists(sibling))
        {
            message += $"\n\nIt looks like the native launcher for '{Path.GetFileName(sibling)}'. Open that file instead.";
        }

        return message;
    }
}
