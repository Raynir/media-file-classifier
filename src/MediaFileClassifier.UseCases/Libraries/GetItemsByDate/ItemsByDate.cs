using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.UseCases.Libraries.GetItemsByDate;

/// <summary>
/// The open library's items by year or by month, oldest first (MFC-868).
/// </summary>
/// <param name="ByMonth">Whether the bars are months instead of years.</param>
/// <param name="Bars">The bars, with the empty ones between others; none for a library without items.</param>
public sealed record ItemsByDate(bool ByMonth, IReadOnlyList<ItemsByDateBar> Bars);

/// <summary>
/// The items of one year or month, or of everything before or after the years shown.
/// </summary>
/// <param name="From">The first local day, or <see langword="null"/> for the bar "Earlier".</param>
/// <param name="To">The local day after the last one, or <see langword="null"/> for the bar "Later".</param>
/// <param name="Count">The number of items.</param>
public sealed record ItemsByDateBar(DateTime? From, DateTime? To, int Count)
{
    /// <summary>
    /// Gets the value of the Date filter that finds exactly these items.
    /// </summary>
    public DateRangeValue FilterValue => new(null, AtMidnight(From), AtMidnight(To));

    // With the system's offset, as the filter's editor and chip read the days in local time.
    private static DateTimeOffset? AtMidnight(DateTime? day) => day is { } value ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Local)) : null;
}
