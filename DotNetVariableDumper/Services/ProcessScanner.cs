using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DotNetVariableDumper.Services;

/// <param name="Runtime">".NET", ".NET Framework", or empty when no runtime was detected.</param>
public sealed record ProcessEntry(int Id, string Name, string Runtime, bool Is32Bit, string WindowTitle);

/// <summary>Lists running processes and works out which ones host .NET.</summary>
public static class ProcessScanner
{
    public static Task<List<ProcessEntry>> ScanAsync() => Task.Run(() =>
    {
        var entries = new List<ProcessEntry>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id != Environment.ProcessId && Describe(process) is { } entry)
                    entries.Add(entry);
            }
        }

        return entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Id).ToList();
    });

    /// <summary>True for a 32-bit process. Throws <see cref="Win32Exception"/> if access is denied.</summary>
    internal static bool Is32Bit(Process process)
    {
        if (!Environment.Is64BitOperatingSystem)
            return true;
        if (!IsWow64Process(process.Handle, out bool isWow64))
            throw new Win32Exception();
        return isWow64;
    }

    private static ProcessEntry? Describe(Process process)
    {
        try
        {
            string runtime = "";
            foreach (ProcessModule module in process.Modules)
            {
                string? found = module.ModuleName.ToLowerInvariant() switch
                {
                    "coreclr.dll" => ".NET",
                    "clr.dll" or "mscorwks.dll" => ".NET Framework",
                    _ => null,
                };
                if (found is not null)
                {
                    runtime = found;
                    break;
                }
            }

            return new ProcessEntry(
                process.Id, process.ProcessName, runtime, Is32Bit(process), process.MainWindowTitle);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            // Protected, elevated or already gone. It could not be attached to anyway.
            return null;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWow64Process(IntPtr process, [MarshalAs(UnmanagedType.Bool)] out bool isWow64);
}
