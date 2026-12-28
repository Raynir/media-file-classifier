using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MediaFileClassifier.UseCases.LibraryPackages.FlatExport;

/// <summary>
/// Writes the rows of a flat export as CSV or JSON (E07-S08-T03, D927). A cell is <see langword="null"/>, a string, a
/// number, a <see cref="bool"/>, a <see cref="DateTimeOffset"/>, a <see cref="DateTime"/> or a list of strings.
/// </summary>
public static class FlatExportFile
{
    /// <summary>
    /// The longest text a CSV cell holds: a spreadsheet silently cuts a cell at 32,767 characters.
    /// </summary>
    public const int MaxCsvCellLength = 32000;

    /// <summary>
    /// The separator between the entries of a list in a CSV cell (D927).
    /// </summary>
    public const string ListSeparator = "; ";

    /// <summary>
    /// Writes the header of a CSV file, with the byte order mark spreadsheets need to read UTF-8.
    /// </summary>
    /// <param name="output">The stream.</param>
    /// <param name="columns">The column names.</param>
    /// <returns>The writer, to pass to <see cref="WriteCsvRow"/>.</returns>
    public static StreamWriter StartCsv(Stream output, IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);

        var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true) { NewLine = "\r\n" };
        WriteCsvLine(writer, columns);
        return writer;
    }

    /// <summary>
    /// Writes one CSV row.
    /// </summary>
    /// <param name="writer">The writer from <see cref="StartCsv"/>.</param>
    /// <param name="cells">The cells, one per column.</param>
    public static void WriteCsvRow(StreamWriter writer, IReadOnlyList<object?> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);

        WriteCsvLine(writer, [.. cells.Select(CsvText)]);
    }

    /// <summary>
    /// Writes one item to a JSON array.
    /// </summary>
    /// <param name="json">The writer, inside the array.</param>
    /// <param name="columns">The column names.</param>
    /// <param name="cells">The cells, one per column.</param>
    public static void WriteJsonRow(Utf8JsonWriter json, IReadOnlyList<string> columns, IReadOnlyList<object?> cells)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(cells);

        json.WriteStartObject();
        for (var i = 0; i < columns.Count; i++)
        {
            json.WritePropertyName(columns[i]);
            WriteJsonValue(json, cells[i]);
        }

        json.WriteEndObject();
    }

    /// <summary>
    /// Gets the text of a CSV cell: lists joined, long text cut, and text a spreadsheet would run as a formula marked as text.
    /// </summary>
    /// <param name="cell">The cell.</param>
    /// <returns>The text; empty for <see langword="null"/>.</returns>
    public static string CsvText(object? cell)
    {
        switch (cell)
        {
            case null:
                return string.Empty;
            case bool flag:
                return flag ? "yes" : "no";
            case int number:
                return number.ToString(CultureInfo.InvariantCulture);
            case long number:
                return number.ToString(CultureInfo.InvariantCulture);
            case double number:
                return number.ToString("0.###", CultureInfo.InvariantCulture);
            case decimal number:
                return number.ToString("0.###############", CultureInfo.InvariantCulture);
            case DateTimeOffset moment:
                return moment.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            case DateTime moment:
                return moment.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            case IReadOnlyList<string> list:
                return GuardText(string.Join(ListSeparator, list));
            case string text:
                return GuardText(text);
            default:
                throw new InvalidOperationException($"A flat export can't write a {cell.GetType().Name}.");
        }
    }

    private static void WriteJsonValue(Utf8JsonWriter json, object? cell)
    {
        switch (cell)
        {
            case null:
                json.WriteNullValue();
                break;
            case string text:
                json.WriteStringValue(text);
                break;
            case bool flag:
                json.WriteBooleanValue(flag);
                break;
            case int number:
                json.WriteNumberValue(number);
                break;
            case long number:
                json.WriteNumberValue(number);
                break;
            case double number:
                json.WriteNumberValue(number);
                break;
            case decimal number:
                json.WriteNumberValue(number);
                break;
            case DateTimeOffset moment:
                json.WriteStringValue(moment.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                break;
            case DateTime moment:
                json.WriteStringValue(moment.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
                break;
            case IReadOnlyList<string> list:
                json.WriteStartArray();
                foreach (var entry in list)
                {
                    json.WriteStringValue(entry);
                }

                json.WriteEndArray();
                break;
            case IReadOnlyList<KeyValuePair<string, object?>> properties:
                json.WriteStartObject();
                foreach (var (name, value) in properties)
                {
                    json.WritePropertyName(name);
                    WriteJsonValue(json, value);
                }

                json.WriteEndObject();
                break;
            default:
                throw new InvalidOperationException($"A flat export can't write a {cell.GetType().Name}.");
        }
    }

    private static string GuardText(string text)
    {
        if (text.Length > MaxCsvCellLength)
        {
            text = string.Concat(text.AsSpan(0, MaxCsvCellLength - 1), "…");
        }

        // A cell that starts like a formula would run in a spreadsheet: a leading apostrophe makes it plain text.
        return text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + text : text;
    }

    private static void WriteCsvLine(StreamWriter writer, IReadOnlyList<string> cells)
    {
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0)
            {
                writer.Write(',');
            }

            var cell = cells[i];
            if (cell.AsSpan().IndexOfAny(",\"\r\n") >= 0)
            {
                writer.Write('"');
                writer.Write(cell.Replace("\"", "\"\"", StringComparison.Ordinal));
                writer.Write('"');
            }
            else
            {
                writer.Write(cell);
            }
        }

        writer.WriteLine();
    }
}
