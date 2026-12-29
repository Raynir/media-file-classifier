using System.Globalization;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// Reads and writes the values of a range filter's boxes (D1191, D1195): a length as <c>1:30</c>, a size in megabytes.
/// </summary>
public static class RangeText
{
    private const double Kilobyte = 1024;
    private const double Megabyte = Kilobyte * 1024;
    private const double Gigabyte = Megabyte * 1024;

    // No file is longer or larger than these; more than this can't be shown as a time.
    private const double MaxSeconds = 1_000_000d * 3600;
    private const double MaxBytes = 1_000_000d * Gigabyte;

    /// <summary>
    /// Reads what was typed into a box.
    /// </summary>
    /// <param name="text">The text, not empty.</param>
    /// <param name="format">How to read it.</param>
    /// <param name="culture">The culture of the decimal separator.</param>
    /// <returns>The value in the filter's unit (seconds, bytes or a plain number), or <c>null</c> when it can't be read.</returns>
    public static double? Parse(string text, RangeFormat format, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.Trim();
        var value = format switch
        {
            RangeFormat.Duration => Seconds(text, culture),
            RangeFormat.FileSize => Bytes(text, culture),
            RangeFormat.Exact => CustomFieldFormat.TryReadNumber(text, culture, out var exact) ? exact.Number : null,
            _ => Number(text, culture),
        };
        return value is { } number && double.IsFinite(number) && (format is RangeFormat.Number or RangeFormat.Exact || (number >= 0 && number <= Limit(format))) ? number : null;
    }

    /// <summary>
    /// Writes a value as a box shows it.
    /// </summary>
    /// <param name="value">The value in the filter's unit.</param>
    /// <param name="format">How to write it.</param>
    /// <param name="culture">The culture.</param>
    /// <returns>The text.</returns>
    public static string Box(double value, RangeFormat format, CultureInfo culture) => format switch
    {
        RangeFormat.Duration => Length(TimeSpan.FromSeconds(Math.Clamp(Math.Round(value), 0, MaxSeconds)), culture),
        RangeFormat.FileSize => (value / Megabyte).ToString("0.##", culture),
        // A decimal has no rounding noise, but holds nothing beyond 28 digits.
        RangeFormat.Exact when Math.Abs(value) < 1e28 => ((decimal)value).ToString("0.###############", culture),
        RangeFormat.Exact => value.ToString(culture),
        _ => value.ToString("0.##", culture),
    };

    /// <summary>
    /// Writes a value as a chip shows it.
    /// </summary>
    /// <param name="value">The value in the filter's unit.</param>
    /// <param name="format">How to write it.</param>
    /// <param name="unit">The unit of a plain number, or <c>null</c>.</param>
    /// <param name="localizer">The localizer.</param>
    /// <returns>The text.</returns>
    public static string Chip(double value, RangeFormat format, string? unit, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        var culture = CultureInfo.CurrentCulture;
        if (format == RangeFormat.FileSize)
        {
            var (size, key) = value >= Gigabyte ? (value / Gigabyte, "FileSize_Gigabytes")
                : value >= Megabyte ? (value / Megabyte, "FileSize_Megabytes")
                : (value / Kilobyte, "FileSize_Kilobytes");
            return localizer.Format(key, size.ToString("0.##", culture));
        }

        var text = Box(value, format, culture);
        return unit is null || format == RangeFormat.Duration ? text : text + " " + unit;
    }

    private static double Limit(RangeFormat format) => format == RangeFormat.Duration ? MaxSeconds : MaxBytes;

    // From a day on, the hours go on counting: 25:00:00, not 1:00:00.
    private static string Length(TimeSpan value, CultureInfo culture) =>
        value.TotalDays >= 1 ? Format.Timestamp(value, culture) : Format.Duration(value, culture);

    private static double? Number(string text, CultureInfo culture) =>
        double.TryParse(text, NumberStyles.Float, culture, out var number) ? number : null;

    // 1:30, 1:02:30, "90 s", "5 min", or a plain number of minutes.
    private static double? Seconds(string text, CultureInfo culture)
    {
        if (text.Contains(':', StringComparison.Ordinal))
        {
            var parts = text.Split(':');
            if (parts.Length > 3)
            {
                return null;
            }

            var total = 0d;
            for (var i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.None, culture, out var part) || (i > 0 && part > 59))
                {
                    return null;
                }

                total = (total * 60) + part;
            }

            return total;
        }

        return Suffixed(text, culture, 60, ("min", 60), ("s", 1));
    }

    // "25" (megabytes), "500 KB", "1.5 GB".
    private static double? Bytes(string text, CultureInfo culture) =>
        Suffixed(text, culture, Megabyte, ("KB", Kilobyte), ("MB", Megabyte), ("GB", Gigabyte));

    private static double? Suffixed(string text, CultureInfo culture, double plain, params (string Suffix, double Factor)[] units)
    {
        var factor = plain;
        foreach (var (suffix, unit) in units)
        {
            if (text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                (factor, text) = (unit, text[..^suffix.Length].TrimEnd());
                break;
            }
        }

        return Number(text, culture) is { } number ? Math.Round(number * factor) : null;
    }
}
