namespace DotNetVariableDumper.Models;

/// <summary>User-adjustable settings for a dump. Only live mode uses them today.</summary>
public sealed record DumpOptions
{
    /// <summary>Include types from System.*, Microsoft.* and the shared framework.</summary>
    public bool IncludeFrameworkTypes { get; init; }

    /// <summary>Walk object references and read instance fields as well as statics.</summary>
    public bool IncludeInstanceFields { get; init; } = true;

    /// <summary>How many objects of each type to report.</summary>
    public int MaxInstancesPerType { get; init; } = 10;

    /// <summary>Upper bound on objects visited, so huge heaps still finish.</summary>
    public int MaxObjectsVisited { get; init; } = 2_000_000;
}

/// <summary>Progress message. <see cref="Percent"/> is null when the total is unknown.</summary>
public readonly record struct DumpProgress(string Message, int? Percent = null);
