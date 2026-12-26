using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotNetVariableDumper.Models;

namespace DotNetVariableDumper.Services;

/// <summary>Writes a <see cref="DumpResult"/> to disk as JSON or CSV.</summary>
public static class ExportService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // Keeps quotes and non-ASCII text readable. The output is a file, not HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Picks the format from the extension: .csv writes CSV, anything else writes JSON.</summary>
    public static Task ExportAsync(DumpResult result, string path, CancellationToken cancellationToken = default) =>
        Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase)
            ? WriteCsvAsync(result, path, cancellationToken)
            : WriteJsonAsync(result, path, cancellationToken);

    private static async Task WriteJsonAsync(DumpResult result, string path, CancellationToken cancellationToken)
    {
        await using var stream = File.Create(path);
        await JsonSerializer.SerializeAsync(stream, result, JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteCsvAsync(DumpResult result, string path, CancellationToken cancellationToken)
    {
        // The byte order mark makes Excel detect UTF-8.
        await using var writer = new StreamWriter(path, append: false, new UTF8Encoding(true));
        await writer.WriteLineAsync("Module,DeclaringType,FieldName,FieldType,Value,Source,IsConstant,IsInferred")
                    .ConfigureAwait(false);

        foreach (var e in result.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string line = string.Join(',',
                Csv(e.Module), Csv(e.DeclaringType), Csv(e.FieldName), Csv(e.FieldType),
                Csv(e.Value), Csv(e.Source), e.IsConstant ? "true" : "false", e.IsInferred ? "true" : "false");
            await writer.WriteLineAsync(line).ConfigureAwait(false);
        }
    }

    private static string Csv(string text)
    {
        // Names and values come from an untrusted target. A leading apostrophe stops
        // spreadsheets from running them as formulas; plain numbers are left alone.
        if (text.Length > 0 && "=+-@\t\r".Contains(text[0]) &&
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            text = "'" + text;
        }

        return text.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }
}
