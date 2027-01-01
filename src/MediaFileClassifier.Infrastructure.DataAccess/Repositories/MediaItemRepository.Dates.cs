using System.Globalization;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Search;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Counts the items by date (MFC-868). The rows and the dates are the search's own (<see cref="SearchSql"/>,
/// <see cref="DateFilter"/>), so a count is what the browser shows for the same range.
/// </summary>
internal sealed partial class MediaItemRepository
{
    /// <inheritdoc />
    public Task<(DateTime First, DateTime Last)?> GetDateSpanAsync(DateTime before, CancellationToken cancellationToken = default)
    {
        var sql = new SearchSql();
        var filter = new SearchFilter
        {
            Conditions = [new FilterCondition(new DateFilter(timeProvider), new DateRangeValue(null, null, new DateTimeOffset(before.Ticks, TimeSpan.Zero)))],
        };
        var where = sql.Where(filter);
        var (isClock, clock, instant) = DateFilter.Expressions(sql);
        var text = $"""
            SELECT min(CASE WHEN {isClock} THEN {clock} END) AS "FirstClock", max(CASE WHEN {isClock} THEN {clock} END) AS "LastClock",
                min(CASE WHEN NOT ({isClock}) THEN {instant} END) AS "FirstInstant", max(CASE WHEN NOT ({isClock}) THEN {instant} END) AS "LastInstant"
            FROM "search_document" d {sql.Joins}
            WHERE {where}
            """;

        return connections.ReadAsync<(DateTime First, DateTime Last)?>(
            async (db, token) =>
            {
                var row = (await db.Database.SqlQueryRaw<DateSpanRow>(text, [.. sql.Parameters]).ToListAsync(token).ConfigureAwait(false))[0];
                DateTime?[] dates = [FromClock(row.FirstClock), FromClock(row.LastClock), FromInstant(row.FirstInstant), FromInstant(row.LastInstant)];
                return dates.Min() is { } first && dates.Max() is { } last ? (first, last) : null;
            },
            cancellationToken);

        static DateTime? FromClock(long? milliseconds) => milliseconds is { } value ? DateTime.UnixEpoch.AddMilliseconds(value) : null;

        // A wrong date taken in the first hours of year 1 is before every instant once its offset is taken off.
        DateTime? FromInstant(long? milliseconds) =>
            milliseconds is { } value
                ? DateFilter.ToClock(DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(value, DateTimeOffset.MinValue.ToUnixTimeMilliseconds())), timeProvider.LocalTimeZone)
                : null;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<int>> CountByDateAsync(IReadOnlyList<DateTime> bounds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        ArgumentOutOfRangeException.ThrowIfZero(bounds.Count);

        var sql = new SearchSql();
        var where = sql.Where(new SearchFilter());
        var (isClock, clock, instant) = DateFilter.Expressions(sql);
        var zone = timeProvider.LocalTimeZone;
        var text = $"""
            SELECT CASE WHEN {isClock}
                THEN {RangeOf(clock, DateFilter.WallClockMilliseconds)}
                ELSE {RangeOf(instant, bound => DateFilter.ToInstant(bound, zone).ToUnixTimeMilliseconds())} END AS "Range", count(*) AS "Count"
            FROM "search_document" d {sql.Joins}
            WHERE {where}
            GROUP BY 1
            """;

        return connections.ReadAsync<IReadOnlyList<int>>(
            async (db, token) =>
            {
                var counts = new int[bounds.Count + 1];
                foreach (var row in await db.Database.SqlQueryRaw<DateCountRow>(text, [.. sql.Parameters]).ToListAsync(token).ConfigureAwait(false))
                {
                    counts[row.Range] = row.Count;
                }

                return counts;
            },
            cancellationToken);

        // The newest range first, as most items are in the later ones.
        string RangeOf(string date, Func<DateTime, long> toStored) =>
            "CASE "
            + string.Concat(bounds.Select((bound, index) => string.Create(CultureInfo.InvariantCulture, $"WHEN {date} >= {sql.Add(toStored(bound))} THEN {index + 1} ")).Reverse())
            + "ELSE 0 END";
    }

    private sealed record DateSpanRow(long? FirstClock, long? LastClock, long? FirstInstant, long? LastInstant);

    private sealed record DateCountRow(int Range, int Count);
}
