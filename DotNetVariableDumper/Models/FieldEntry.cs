using System.Text.Json.Serialization;

namespace DotNetVariableDumper.Models;

/// <summary>
/// One discovered field, in the same shape for both modes. The settable properties are the
/// ones that change when the user edits the value.
/// </summary>
public sealed record FieldEntry
{
    public required string DeclaringType { get; init; }

    public required string FieldName { get; init; }

    public required string FieldType { get; init; }

    /// <summary>
    /// The value as display text. Strings are quoted and escaped, and anything in
    /// angle brackets (for example <c>&lt;not initialized&gt;</c>) is a status, not a value.
    /// </summary>
    public required string Value { get; set; }

    /// <summary>Where the value came from, for example "Constant table" or "inferred from .cctor".</summary>
    public required string Source { get; set; }

    /// <summary>True for compile-time constants (<c>const</c> fields and enum members).</summary>
    public bool IsConstant { get; init; }

    /// <summary>True when the value was deduced from IL instead of being read directly.</summary>
    public bool IsInferred { get; set; }

    /// <summary>File name of the module that declares the type.</summary>
    public string Module { get; init; } = "";

    [JsonIgnore]
    public FieldKind Kind { get; init; } = FieldKind.Other;

    /// <summary>How to change the value, or null when it is read-only.</summary>
    [JsonIgnore]
    public EditInfo? Edit { get; set; }
}
