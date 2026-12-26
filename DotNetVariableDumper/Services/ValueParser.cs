using System.Globalization;
using System.Text;
using DotNetVariableDumper.Models;

namespace DotNetVariableDumper.Services;

/// <summary>Turns text typed by the user into a value. The reverse of <see cref="ValueFormatter"/>.</summary>
public static class ValueParser
{
    /// <summary>Text to start editing from: no quotes on strings, and just the name for enums.</summary>
    public static string ToEditText(FieldEntry entry)
    {
        string value = entry.Value;
        if (value.StartsWith('<') || value == "null")
            return "";
        if (value.Length >= 2 && value[0] == value[^1] && value[0] is '"' or '\'')
            return value[1..^1];

        // "Green (2)" becomes "Green".
        int number = value.LastIndexOf(" (", StringComparison.Ordinal);
        return entry.Edit?.EnumMembers is not null && number > 0 ? value[..number] : value;
    }

    /// <summary>Parses text for a field. Throws <see cref="DumperException"/> with a readable reason.</summary>
    public static object Parse(string text, EditInfo edit)
    {
        if (edit.EnumMembers is { Count: > 0 } members && ParseEnum(text, members, edit.ValueKind) is { } number)
            return number;
        return Parse(text, edit.ValueKind);
    }

    /// <summary>Formats a value that was just written, the same way a dump would show it.</summary>
    public static string Format(object value, EditInfo edit) =>
        edit.EnumMembers is { } members ? ValueFormatter.FormatEnum(value, members) : ValueFormatter.Format(value);

    private static object Parse(string text, FieldKind kind)
    {
        if (kind == FieldKind.String)
            return Unescape(text);
        if (kind == FieldKind.Char)
        {
            // A lone backslash or space is a valid character, so only unescape longer text.
            string c = text.Length == 1 ? text : Unescape(text);
            return c.Length == 1 ? c[0] : throw new DumperException("Enter exactly one character.");
        }

        text = text.Trim();
        var culture = CultureInfo.InvariantCulture;
        try
        {
            return kind switch
            {
                FieldKind.Bool => text switch
                {
                    "1" => true,
                    "0" => false,
                    _ => bool.Parse(text),
                },
                FieldKind.Float => float.Parse(text, NumberStyles.Float, culture),
                FieldKind.Double => double.Parse(text, NumberStyles.Float, culture),
                FieldKind.Decimal => decimal.Parse(text, NumberStyles.Number, culture),
                _ => ParseInteger(text, kind),
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new DumperException($"'{text}' is not a valid value. Expected {DescribeRange(kind)}.", ex);
        }
    }

    private static object ParseInteger(string text, FieldKind kind)
    {
        bool isHex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        // Int128 holds every supported integer, so the checked casts below catch all overflows.
        var value = isHex
            ? (Int128)ulong.Parse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : Int128.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        return checked(kind switch
        {
            FieldKind.SByte => (object)(sbyte)value,
            FieldKind.Byte => (byte)value,
            FieldKind.Short => (short)value,
            FieldKind.UShort => (ushort)value,
            FieldKind.Int => (int)value,
            FieldKind.UInt => (uint)value,
            FieldKind.Long => (long)value,
            FieldKind.ULong => (ulong)value,
            FieldKind.NInt => (nint)value,
            FieldKind.NUInt => (nuint)value,
            _ => throw new DumperException($"{kind} fields cannot be edited."),
        });
    }

    /// <summary>Accepts "Name" or "A | B". Returns null for anything else, such as a plain number.</summary>
    private static object? ParseEnum(string text, IReadOnlyList<(string Name, object? Value)> members, FieldKind kind)
    {
        Int128 bits = 0;
        foreach (string part in text.Split('|', StringSplitOptions.TrimEntries))
        {
            var match = members.FirstOrDefault(m => m.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (match.Value is null)
                return null;
            bits |= Int128.Parse(ValueFormatter.Format(match.Value), CultureInfo.InvariantCulture);
        }

        return ParseInteger(bits.ToString(CultureInfo.InvariantCulture), kind);
    }

    private static string DescribeRange(FieldKind kind) => kind switch
    {
        FieldKind.Bool => "true or false",
        FieldKind.SByte => $"a whole number from {sbyte.MinValue} to {sbyte.MaxValue}",
        FieldKind.Byte => $"a whole number from 0 to {byte.MaxValue}",
        FieldKind.Short => $"a whole number from {short.MinValue} to {short.MaxValue}",
        FieldKind.UShort => $"a whole number from 0 to {ushort.MaxValue}",
        FieldKind.Int => $"a whole number from {int.MinValue} to {int.MaxValue}",
        FieldKind.UInt => $"a whole number from 0 to {uint.MaxValue}",
        FieldKind.Long => $"a whole number from {long.MinValue} to {long.MaxValue}",
        FieldKind.ULong => $"a whole number from 0 to {ulong.MaxValue}",
        FieldKind.NInt or FieldKind.NUInt => "a whole number that fits in a pointer",
        _ => "a number such as 12.5",
    };

    private static string Unescape(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\')
            {
                builder.Append(text[i]);
                continue;
            }

            char code = ++i < text.Length ? text[i] : '?';
            if (code == 'u' && i + 4 < text.Length &&
                ushort.TryParse(text.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, null, out ushort unit))
            {
                builder.Append((char)unit);
                i += 4;
                continue;
            }

            builder.Append(code switch
            {
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                '0' => '\0',
                '\\' or '"' or '\'' => code,
                _ => throw new DumperException("Unknown escape after '\\'. Type \\\\ for a single backslash."),
            });
        }

        return builder.ToString();
    }
}
