namespace DotNetVariableDumper.Services;

/// <summary>Tells the user's own modules apart from the .NET libraries.</summary>
internal static class FrameworkFilter
{
    private static readonly string[] Folders =
        [@"\dotnet\shared\", @"\Microsoft.NET\", @"\Windows\assembly\"];

    private static readonly string[] Prefixes =
        ["System.", "Microsoft.", "Windows.", "PresentationFramework", "PresentationCore", "PresentationUI",
         "UIAutomation", "mscorlib", "netstandard", "WindowsBase", "WindowsFormsIntegration"];

    public static bool IsFramework(string? modulePath)
    {
        if (string.IsNullOrEmpty(modulePath))
            return false;
        if (Folders.Any(f => modulePath.Contains(f, StringComparison.OrdinalIgnoreCase)))
            return true;

        // Self-contained apps keep the framework in their own folder, so check names too.
        string name = Path.GetFileName(modulePath);
        return name.Equals("System.dll", StringComparison.OrdinalIgnoreCase) ||
               Prefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }
}
