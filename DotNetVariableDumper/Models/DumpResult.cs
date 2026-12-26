namespace DotNetVariableDumper.Models;

/// <summary>Everything one dump produced. This is also the root object of a JSON export.</summary>
public sealed record DumpResult
{
    /// <summary>File path, or process name and PID.</summary>
    public required string Target { get; init; }

    public required DumpMode Mode { get; init; }

    /// <summary>Target framework (static mode) or CLR version (live mode).</summary>
    public string Runtime { get; init; } = "";

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>Non-fatal problems, such as limits that were hit or types that could not be read.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public required IReadOnlyList<FieldEntry> Entries { get; init; }
}
