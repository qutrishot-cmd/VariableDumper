namespace DotNetVariableDumper.Models;

/// <summary>Says how a field's value can be changed. Fields without one are read-only.</summary>
/// <param name="ValueKind">Type of the raw value. For an enum this is its underlying integer type.</param>
/// <param name="Target">Location of the value. Only the dumper that created it knows what it means.</param>
public sealed record EditInfo(FieldKind ValueKind, object Target)
{
    /// <summary>Names to choose from when the field is an enum.</summary>
    public IReadOnlyList<(string Name, object? Value)>? EnumMembers { get; init; }

    /// <summary>Something the user should know before changing this field.</summary>
    public string? Note { get; init; }
}
