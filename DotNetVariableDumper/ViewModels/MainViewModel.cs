using DotNetVariableDumper.Models;
using DotNetVariableDumper.Services;

namespace DotNetVariableDumper.ViewModels;

/// <summary>
/// UI state and commands, with no reference to Windows Forms. The form calls the methods,
/// listens to the events and redraws itself from the properties.
/// Members are meant to be used from the UI thread; the heavy work runs in the dumpers.
/// </summary>
public sealed class MainViewModel : IDisposable
{
    private readonly StaticVariableDumper _static = new();
    private readonly LiveVariableDumper _live = new();

    // Each mode keeps its own result, so switching back and forth loses nothing.
    private readonly Dictionary<DumpMode, DumpResult> _results = [];
    private CancellationTokenSource? _cancellation;
    private DumpMode _mode = DumpMode.Static;
    private DumpOptions _options = new();
    private IReadOnlySet<FieldKind> _visibleKinds = Enum.GetValues<FieldKind>().ToHashSet();

    /// <summary>Raised when any property other than <see cref="Result"/> may have changed.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised when a different <see cref="Result"/> should be shown.</summary>
    public event EventHandler? ResultChanged;

    public event EventHandler<DumpProgress>? ProgressChanged;

    public DumpMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value || IsBusy)
                return;
            _mode = value;
            StatusText = DescribeState();
            OnResultChanged();
            OnStateChanged();
        }
    }

    public DumpOptions Options
    {
        get => _options;
        set
        {
            _options = value;
            OnStateChanged();
        }
    }

    /// <summary>Which field types are listed. Exports always contain every type.</summary>
    public IReadOnlySet<FieldKind> VisibleKinds
    {
        get => _visibleKinds;
        set
        {
            _visibleKinds = value;
            if (!IsBusy)
                StatusText = DescribeState();
            OnResultChanged();
            OnStateChanged();
        }
    }

    /// <summary>The entries of <see cref="Result"/> that pass the type picker.</summary>
    public IReadOnlyList<FieldEntry> VisibleEntries =>
        Result?.Entries.Where(e => _visibleKinds.Contains(e.Kind)).ToList() ?? [];

    public DumpResult? Result => _results.GetValueOrDefault(Mode);

    public string? TargetDescription => Dumper.TargetDescription;

    public string StatusText { get; private set; } = "Open a .NET DLL or EXE to begin.";

    public bool IsBusy { get; private set; }

    public bool CanOpenFile => !IsBusy;

    public bool CanAttach => !IsBusy && Mode == DumpMode.Live;

    public bool CanDump => !IsBusy && Dumper.IsLoaded;

    public bool CanExport => !IsBusy && Result is { Entries.Count: > 0 };

    public bool HasUnsavedChanges => _static.HasUnsavedChanges;

    public bool CanSaveModified => !IsBusy && Mode == DumpMode.Static && HasUnsavedChanges;

    /// <summary>Full path of the open assembly, or null.</summary>
    public string? AssemblyPath => _static.FilePath;

    public bool CanEdit(FieldEntry? entry) => !IsBusy && entry?.Edit is not null;

    public bool CanCancel => _cancellation is { IsCancellationRequested: false };

    /// <summary>The engine for the current mode. Everything after loading goes through the interface.</summary>
    private IVariableDumper Dumper => Mode == DumpMode.Static ? _static : _live;

    /// <summary>Opens an assembly in static mode or a memory dump in live mode.</summary>
    public Task OpenFileAsync(string path) => RunAsync($"Opening {Path.GetFileName(path)}...", async () =>
    {
        await (Mode == DumpMode.Static ? _static.LoadAsync(path) : _live.OpenDumpFileAsync(path));
        ClearResult();
    });

    public Task AttachAsync(int processId) => RunAsync($"Attaching to PID {processId}...", async () =>
    {
        await _live.AttachAsync(processId);
        ClearResult();
    });

    /// <summary>Changes one field: in the process's memory, or in the open assembly until it is saved.</summary>
    public async Task SetValueAsync(FieldEntry entry, string text, bool force = false)
    {
        await RunAsync($"Changing {entry.FieldName}...", () => Dumper.SetValueAsync(entry, text, force));
        StatusText = Mode == DumpMode.Static
            ? $"Changed {entry.FieldName}. Click Save Modified to write it to a file."
            : $"Changed {entry.FieldName} in the running process.";
        OnStateChanged();
    }

    public async Task SaveModifiedAsync(string path)
    {
        await RunAsync("Saving...", () => _static.SaveAsync(path));
        StatusText = $"Saved modified assembly to {path}";
        OnStateChanged();
    }

    public async Task DumpAsync()
    {
        using var cancellation = _cancellation = new CancellationTokenSource();
        try
        {
            await RunAsync("Dumping...", async () =>
            {
                var progress = new Progress<DumpProgress>(p =>
                {
                    // Reports are posted, so the last few can arrive after the work is done.
                    if (IsBusy)
                        ProgressChanged?.Invoke(this, p);
                });
                _results[Mode] = await Dumper.DumpAsync(Options, progress, cancellation.Token);
                OnResultChanged();
            });
        }
        catch (OperationCanceledException)
        {
            StatusText = "Dump canceled.";
        }
        finally
        {
            _cancellation = null;
            OnStateChanged();
        }
    }

    public void Cancel()
    {
        _cancellation?.Cancel();
        OnStateChanged();
    }

    public async Task ExportAsync(string path)
    {
        if (Result is not { } result)
            return;
        await RunAsync("Exporting...", () => Task.Run(() => ExportService.ExportAsync(result, path)));
        StatusText = $"Exported {result.Entries.Count:N0} fields to {path}";
        OnStateChanged();
    }

    public void Dispose()
    {
        _static.Dispose();
        _live.Dispose();
    }

    /// <summary>Marks the view model busy around an operation. Exceptions go to the caller.</summary>
    private async Task RunAsync(string status, Func<Task> operation)
    {
        IsBusy = true;
        StatusText = status;
        OnStateChanged();
        try
        {
            await operation();
        }
        finally
        {
            IsBusy = false;
            StatusText = DescribeState();
            OnStateChanged();
        }
    }

    private void ClearResult()
    {
        _results.Remove(Mode);
        OnResultChanged();
    }

    private string DescribeState() => this switch
    {
        { Result: { } result } => DescribeCount(result.Entries.Count) +
            (result.Warnings.Count > 0 ? $", {result.Warnings.Count:N0} warning(s)" : ""),
        { Dumper.IsLoaded: true } => "Ready. Click Dump to read the fields.",
        { Mode: DumpMode.Static } => "Open a .NET DLL or EXE to begin.",
        _ => "Attach to a process or open a memory dump to begin.",
    };

    private string DescribeCount(int total)
    {
        int visible = VisibleEntries.Count;
        return visible == total ? $"{total:N0} fields" : $"{visible:N0} of {total:N0} fields";
    }

    private void OnStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private void OnResultChanged() => ResultChanged?.Invoke(this, EventArgs.Empty);
}
