using DotNetVariableDumper.Models;

namespace DotNetVariableDumper.Services;

/// <summary>Common contract for both modes, so the UI never needs to know which engine is running.</summary>
public interface IVariableDumper : IDisposable
{
    DumpMode Mode { get; }

    /// <summary>True once a file or process has been selected and validated.</summary>
    bool IsLoaded { get; }

    /// <summary>Short text describing the loaded target, or null.</summary>
    string? TargetDescription { get; }

    /// <summary>Reads all fields on a background thread.</summary>
    Task<DumpResult> DumpAsync(
        DumpOptions options, IProgress<DumpProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Changes the value of a field whose <see cref="FieldEntry.Edit"/> is set, then updates the entry.
    /// Throws <see cref="ValueChangedException"/> if the entry may no longer describe the same
    /// object, unless <paramref name="force"/> is true.
    /// </summary>
    Task SetValueAsync(FieldEntry entry, string text, bool force = false);

    /// <summary>Forgets the current target.</summary>
    void Unload();
}

/// <summary>An expected failure whose message is ready to show to the user.</summary>
public class DumperException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The target's value differs from the one the user was looking at.</summary>
public sealed class ValueChangedException(string currentValue)
    : DumperException(
        $"This object's value has changed since the last dump. It is now {currentValue}.\n\n" +
        "That is normal for a value that updates often, but it can also mean that a different object now uses this address.");
