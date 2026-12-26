using System.Globalization;
using System.Text;

namespace DotNetVariableDumper.Services;

/// <summary>Turns raw values into display text. Shared so both modes print values the same way.</summary>
public static class ValueFormatter
{
    private const int MaxHexBytes = 256;

    /// <summary>Formats a primitive, string or null using C#-like, culture-independent syntax.</summary>
    public static string Format(object? value) => value switch
    {
        null => "null",
        string s => Quote(s),
        char c => $"'{Escape(c, '\'')}'",
        bool b => b ? "true" : "false",
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "null",
    };

    public static string Quote(string text)
    {
        var builder = new StringBuilder(text.Length + 2).Append('"');
        foreach (char c in text)
            builder.Append(Escape(c, '"'));
        return builder.Append('"').ToString();
    }

    /// <summary>Formats raw data as "[N bytes] 01 02 03 ...".</summary>
    public static string Hex(ReadOnlySpan<byte> data)
    {
        var builder = new StringBuilder($"[{data.Length} bytes]");
        foreach (byte b in data[..Math.Min(data.Length, MaxHexBytes)])
            builder.Append(' ').Append(b.ToString("X2"));
        if (data.Length > MaxHexBytes)
            builder.Append(" ...");
        return builder.ToString();
    }

    /// <summary>
    /// Formats an enum value as "Name (1)". Combined flags become "A | B (3)", and
    /// values with no matching members stay numeric.
    /// </summary>
    public static string FormatEnum(object value, IEnumerable<(string Name, object? Value)> members)
    {
        ulong bits = ToBits(value);
        string number = Format(value);
        var known = members.Where(m => m.Value is not null)
                           .Select(m => (m.Name, Bits: ToBits(m.Value!)))
                           .ToList();

        foreach (var (name, memberBits) in known)
        {
            if (memberBits == bits)
                return $"{name} ({number})";
        }

        // Greedily cover the value with members, largest first.
        ulong remaining = bits;
        var parts = new List<string>();
        foreach (var (name, memberBits) in known.OrderByDescending(m => m.Bits))
        {
            if (memberBits != 0 && (remaining & memberBits) == memberBits)
            {
                parts.Insert(0, name);
                remaining &= ~memberBits;
            }
        }

        return remaining == 0 && parts.Count > 0 ? $"{string.Join(" | ", parts)} ({number})" : number;
    }

    private static ulong ToBits(object value) => value switch
    {
        ulong u => u,
        char c => c,
        bool b => b ? 1UL : 0UL,
        _ => unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture)),
    };

    private static string Escape(char c, char quote) => c switch
    {
        '\\' => "\\\\",
        '\0' => "\\0",
        '\n' => "\\n",
        '\r' => "\\r",
        '\t' => "\\t",
        _ when c == quote => "\\" + c,
        _ when char.IsControl(c) || char.IsSurrogate(c) && quote == '\'' => $"\\u{(int)c:X4}",
        _ => c.ToString(),
    };
}
