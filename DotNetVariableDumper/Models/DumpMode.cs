namespace DotNetVariableDumper.Models;

/// <summary>Which engine produces the values.</summary>
public enum DumpMode
{
    /// <summary>Reads a DLL/EXE from disk without running it (AsmResolver).</summary>
    Static,

    /// <summary>Reads a running process or a memory dump (ClrMD).</summary>
    Live,
}
