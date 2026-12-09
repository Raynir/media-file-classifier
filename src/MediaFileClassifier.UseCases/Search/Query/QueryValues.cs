using System.Globalization;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.UseCases.Search.Query;

/// <summary>
/// Reads and writes the operator values that need no library: media types, yes or no, and dates. Values ignore case.
/// </summary>
public static class QueryValues
{
    private static readonly Dictionary<string, MediaType> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image"] = MediaType.Image,
        ["photo"] = MediaType.Image,
        ["video"] = MediaType.Video,
        ["animated"] = MediaType.AnimatedImage,
        ["gif"] = MediaType.AnimatedImage,
        [nameof(MediaType.Image)] = MediaType.Image,
        [nameof(MediaType.AnimatedImage)] = MediaType.AnimatedImage,
        [nameof(MediaType.Video)] = MediaType.Video,
    };

    /// <summary>
    /// Reads a <c>type:</c> value.
    /// </summary>
    /// <param name="value">The value: image or photo, video, animated or gif.</param>
    /// <param name="type">The media type, when the value is one.</param>
    /// <returns>Whether the value names a media type.</returns>
    public static bool TryParseType(string value, out MediaType type) => Types.TryGetValue(value, out type);

    /// <summary>
    /// Writes a media type as a <c>type:</c> value.
    /// </summary>
    /// <param name="type">The media type.</param>
    /// <returns>image, animated or video.</returns>
    public static string FormatType(MediaType type) => type switch
    {
        MediaType.Image => "image",
        MediaType.AnimatedImage => "animated",
        MediaType.Video => "video",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    /// <summary>
    /// Reads a <c>favorite:</c> value.
    /// </summary>
    /// <param name="value">yes or true, no or false.</param>
    /// <param name="favorite">The answer, when the value is one.</param>
    /// <returns>Whether the value is yes or no.</returns>
    public static bool TryParseYesNo(string value, out bool favorite)
    {
        favorite = value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value.Equals("true", StringComparison.OrdinalIgnoreCase);
        return favorite || value.Equals("no", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Writes a <c>favorite:</c> value.
    /// </summary>
    /// <param name="favorite">The answer.</param>
    /// <returns>yes or no.</returns>
    public static string FormatYesNo(bool favorite) => favorite ? "yes" : "no";

    /// <summary>
    /// Reads an <c>after:</c> or <c>before:</c> value: a year (<c>2023</c>), a month (<c>2023-05</c>) or a day
    /// (<c>2023-05-01</c>), with <c>-</c>, <c>/</c> or <c>.</c> between the parts. The year comes first, in four digits.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="start">The first day of the period.</param>
    /// <param name="end">The day after the period, exclusive.</param>
    /// <returns>Whether the value is a date in one of those forms.</returns>
    public static bool TryParsePeriod(string value, out DateOnly start, out DateOnly end)
    {
        start = end = default;
        var parts = value.Split(['-', '/', '.']);
        if (parts.Length > 3
            || parts[0].Length != 4
            || parts.Skip(1).Any(part => part.Length is < 1 or > 2)
            || !parts.All(part => part.All(char.IsAsciiDigit)))
        {
            return false;
        }

        var numbers = parts.Select(part => int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();
        var (year, month, day) = (numbers[0], numbers.ElementAtOrDefault(1), numbers.ElementAtOrDefault(2));

        // The last year allowed leaves room for the day after the period.
        if (year is < 1 or > 9998 || (parts.Length > 1 && month is < 1 or > 12) || (parts.Length > 2 && (day < 1 || day > DateTime.DaysInMonth(year, month))))
        {
            return false;
        }

        (start, end) = parts.Length switch
        {
            1 => (new DateOnly(year, 1, 1), new DateOnly(year + 1, 1, 1)),
            2 => (new DateOnly(year, month, 1), new DateOnly(year, month, 1).AddMonths(1)),
            _ => (new DateOnly(year, month, day), new DateOnly(year, month, day).AddDays(1)),
        };
        return true;
    }

    /// <summary>
    /// Writes a day as an <c>after:</c> or <c>before:</c> value.
    /// </summary>
    /// <param name="day">The day.</param>
    /// <returns>The day as <c>yyyy-MM-dd</c>.</returns>
    public static string FormatDay(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
