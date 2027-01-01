using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Libraries.GetItemsByDate;

/// <summary>
/// Counts the open library's items by year for the dashboard's chart, or by month when they lie within 24 months
/// (MFC-868, D1362). Returns <see langword="null"/> when no library is open.
/// <para>
/// The date is the Date filter's, and excluded items don't count, so <see cref="ItemsByDateBar.FilterValue"/> shows
/// exactly the items a bar counts. With more than 30 years the first bar has everything before the newest 29. Dates after
/// the current year are mostly wrong, so they share one last bar and don't affect the others.
/// </para>
/// </summary>
public sealed record GetItemsByDateQuery : IRequest<ItemsByDate?>;

/// <summary>
/// Handles <see cref="GetItemsByDateQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="clock">The clock and the local time zone.</param>
public sealed class GetItemsByDateQueryHandler(ILibrarySession session, TimeProvider clock) : IRequestHandler<GetItemsByDateQuery, ItemsByDate?>
{
    /// <summary>
    /// The most months shown as months.
    /// </summary>
    public const int MaxMonths = 24;

    /// <summary>
    /// The most bars of years, with "Earlier" and without "Later".
    /// </summary>
    public const int MaxYears = 30;

    /// <inheritdoc />
    public async Task<ItemsByDate?> Handle(GetItemsByDateQuery request, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library)
        {
            return null;
        }

        var nextYear = new DateTime(clock.GetLocalNow().Year + 1, 1, 1);
        var span = await library.Items.GetDateSpanAsync(nextYear, cancellationToken).ConfigureAwait(false);
        var (byMonth, bounds) = span is var (first, last) ? Divide(first, last) : (false, []);

        // Items added since the span was read may lie before, between or after the bars; the next refresh has them.
        var counts = await library.Items.CountByDateAsync([.. bounds, nextYear], cancellationToken).ConfigureAwait(false);
        var bars = new List<ItemsByDateBar>();
        if (!byMonth && bounds.Count == MaxYears && counts[0] > 0)
        {
            bars.Add(new ItemsByDateBar(null, bounds[0], counts[0]));
        }

        for (var index = 1; index < bounds.Count; index++)
        {
            bars.Add(new ItemsByDateBar(bounds[index - 1], bounds[index], counts[index]));
        }

        if (counts[^1] > 0)
        {
            bars.Add(new ItemsByDateBar(nextYear, null, counts[^1]));
        }

        return new ItemsByDate(byMonth, bars);
    }

    // The starts of the months or years, and the end of the last one.
    private static (bool ByMonth, IReadOnlyList<DateTime> Bounds) Divide(DateTime first, DateTime last)
    {
        var months = ((last.Year - first.Year) * 12) + last.Month - first.Month + 1;
        if (months <= MaxMonths)
        {
            var month = new DateTime(first.Year, first.Month, 1);
            return (true, [.. Enumerable.Range(0, months + 1).Select(month.AddMonths)]);
        }

        // One of the bars is "Earlier" when there are too many years.
        var years = last.Year - first.Year + 1;
        years = years > MaxYears ? MaxYears - 1 : years;
        return (false, [.. Enumerable.Range(last.Year - years + 1, years + 1).Select(year => new DateTime(year, 1, 1))]);
    }
}
