using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MediaFileClassifier.Domain.Metadata.CustomFields;

/// <summary>
/// Writes and reads values of custom fields as text. The editor and a type change use the format of the system; the
/// exports use the invariant one, which every system reads too.
/// </summary>
public static partial class CustomFieldFormat
{
    /// <summary>
    /// The date format of the exports.
    /// </summary>
    public const string IsoDate = "yyyy-MM-dd";

    private const NumberStyles NumberStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

    /// <summary>
    /// Writes a value as the system shows it, without the unit.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="culture">The system's format.</param>
    /// <returns>The text; for a choice, its name.</returns>
    public static string ToText(CustomFieldValue value, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(culture);

        return value.Type switch
        {
            CustomFieldType.Text => value.Text!,
            CustomFieldType.Number => Number(value, culture),
            CustomFieldType.Date => Date(value.Date!.Value, culture),
            CustomFieldType.Choice => value.ChoiceName ?? string.Empty,
            _ => value.Rating!.Value.ToString(CultureInfo.InvariantCulture),
        };
    }

    /// <summary>
    /// Writes a value as the exports hold it: numbers with a dot, dates as 2026-12-24.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The text; for a choice, its name.</returns>
    public static string ToInvariantText(CustomFieldValue value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return value.Type switch
        {
            CustomFieldType.Number => Number(value, CultureInfo.InvariantCulture),
            CustomFieldType.Date => value.Date!.Value.ToString(IsoDate, CultureInfo.InvariantCulture),
            _ => ToText(value, CultureInfo.InvariantCulture),
        };
    }

    /// <summary>
    /// Reads a number typed in the system's format or with a dot. Thousands separators aren't read, so a "1.234" that
    /// could mean 1234 in the system's format is refused instead of guessed.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="culture">The system's format.</param>
    /// <param name="value">The value.</param>
    /// <returns>Whether it's a number of up to 15 digits.</returns>
    public static bool TryReadNumber(string? text, CultureInfo culture, [NotNullWhen(true)] out CustomFieldValue? value)
    {
        ArgumentNullException.ThrowIfNull(culture);

        value = null;
        if (!decimal.TryParse(text, NumberStyle, culture, out var number)
            && ((culture.NumberFormat.NumberGroupSeparator == "." && Grouped().IsMatch(text ?? string.Empty))
                || !decimal.TryParse(text, NumberStyle, CultureInfo.InvariantCulture, out number)))
        {
            return false;
        }

        if (Digits(number) > CustomFieldLimits.NumberDigits)
        {
            return false;
        }

        value = CustomFieldValue.FromNumber((double)number);
        return true;
    }

    /// <summary>
    /// Reads a day typed in the system's short format or as 2026-12-24.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="culture">The system's format.</param>
    /// <param name="value">The value.</param>
    /// <returns>Whether it's a day.</returns>
    public static bool TryReadDate(string? text, CultureInfo culture, [NotNullWhen(true)] out CustomFieldValue? value)
    {
        ArgumentNullException.ThrowIfNull(culture);

        var pattern = DatePattern(culture);
        var single = TwoDigits().Replace(pattern, "$1");
        value = DateOnly.TryParseExact(text, IsoDate, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)
            || DateOnly.TryParseExact(text, [pattern, single, single.Replace("yyyy", "yy", StringComparison.Ordinal)], culture, DateTimeStyles.AllowWhiteSpaces, out date)
            ? CustomFieldValue.FromDate(date)
            : null;
        return value is not null;
    }

    /// <summary>
    /// Converts a value to another type of field, by way of its text (D1183).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="type">The new type.</param>
    /// <param name="culture">The system's format.</param>
    /// <param name="choice">Gives the choice with a name, which it adds when it's new; used for a choice field only.</param>
    /// <returns>The converted value, or <see langword="null"/> when it doesn't fit.</returns>
    public static CustomFieldValue? Convert(CustomFieldValue value, CustomFieldType type, CultureInfo culture, Func<string, CustomFieldValue> choice)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(choice);

        if (value.Type == type)
        {
            return value;
        }

        var text = ToText(value, culture);
        switch (type)
        {
            case CustomFieldType.Text:
                return string.IsNullOrWhiteSpace(text) ? null : CustomFieldValue.FromText(text);
            case CustomFieldType.Number:
                return TryReadNumber(text, culture, out var number) ? number : null;
            case CustomFieldType.Date:
                return TryReadDate(text, culture, out var date) ? date : null;
            case CustomFieldType.Rating:
                return TryReadNumber(text, culture, out var stars) && stars.Number is >= 1 and <= CustomFieldLimits.MaxRating && double.IsInteger(stars.Number.Value)
                    ? CustomFieldValue.FromRating((int)stars.Number.Value)
                    : null;
            default:
                return IsChoiceName(text) ? choice(text) : null;
        }
    }

    /// <summary>
    /// Tells whether a text can be a choice: one line of up to 100 characters.
    /// </summary>
    /// <param name="text">The trimmed text.</param>
    /// <returns>Whether it can.</returns>
    public static bool IsChoiceName(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return !string.IsNullOrWhiteSpace(text) && text.Length <= CustomFieldLimits.ChoiceLength && !text.Any(char.IsControl);
    }

    private static string Number(CustomFieldValue value, CultureInfo culture) => ((decimal)value.Number!.Value).ToString("0.###############", culture);

    // The ISO format for a day the system's calendar doesn't have, as 1850 in the Um al-Qura calendar.
    private static string Date(DateOnly date, CultureInfo culture)
    {
        var calendar = culture.DateTimeFormat.Calendar;
        var day = date.ToDateTime(TimeOnly.MinValue);
        return day < calendar.MinSupportedDateTime || day > calendar.MaxSupportedDateTime
            ? date.ToString(IsoDate, CultureInfo.InvariantCulture)
            : date.ToString(DatePattern(culture), culture);
    }

    // Four digits of the year, so a text made of a date can be read back.
    private static string DatePattern(CultureInfo culture)
    {
        var pattern = culture.DateTimeFormat.ShortDatePattern;
        return pattern.Contains("yyyy", StringComparison.Ordinal) ? pattern : Year().Replace(pattern, "yyyy");
    }

    // The significant digits, or the decimals if there are more of them, as in 0.0001.
    private static int Digits(decimal number)
    {
        var text = Math.Abs(number).ToString("0.############################", CultureInfo.InvariantCulture);
        var decimals = text.Contains('.', StringComparison.Ordinal) ? text.Length - text.IndexOf('.', StringComparison.Ordinal) - 1 : 0;
        return Math.Max(decimals, text.Replace(".", string.Empty, StringComparison.Ordinal).TrimStart('0').Length);
    }

    [GeneratedRegex("y+")]
    private static partial Regex Year();

    // "dd" and "MM", but not the names of days and months ("ddd", "MMM").
    [GeneratedRegex("(?<![dM])([dM])\\1(?!\\1)")]
    private static partial Regex TwoDigits();

    // A group can't start with 0, so 0.125 is a decimal.
    [GeneratedRegex(@"^\s*[-+]?[1-9]\d{0,2}(\.\d{3})+\s*$")]
    private static partial Regex Grouped();
}
