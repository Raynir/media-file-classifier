using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// The date filter (E10-S03): the date taken, else the fallback dates of E03-S03-T04 (video creation time, file
/// modification time), compared in the viewer's local calendar. A date taken with an unknown offset (D105) is a local
/// clock time already and compares as it is; every other date is an instant and compares with the instants at which the
/// range's local days start, so a photo taken at 23:30 on 31 December is in that year.
/// <para>
/// A preset is resolved when the search runs (today's date from <see cref="TimeProvider"/>), so a saved search stays
/// relative; an unknown preset matches nothing. A custom range uses the clock times of <see cref="DateRangeValue.From"/>
/// (inclusive) and <see cref="DateRangeValue.To"/> (exclusive) as local times, whatever offset they carry.
/// </para>
/// </summary>
/// <param name="time">The clock and the local time zone.</param>
internal sealed class DateFilter(TimeProvider time) : FilterDefinition<DateRangeValue>, IFilterPresets, IFilterPresetDates
{
    /// <summary>
    /// The filter's ID.
    /// </summary>
    public const string FilterId = "date";

    /// <summary>
    /// The preset of today.
    /// </summary>
    public const string Today = "today";

    /// <summary>
    /// The preset of the last 7 calendar days, today included.
    /// </summary>
    public const string Last7Days = "last-7-days";

    /// <summary>
    /// The preset of the last 30 calendar days, today included.
    /// </summary>
    public const string Last30Days = "last-30-days";

    /// <summary>
    /// The preset of this calendar year.
    /// </summary>
    public const string ThisYear = "this-year";

    /// <summary>
    /// The preset of the previous calendar year.
    /// </summary>
    public const string LastYear = "last-year";

    /// <summary>
    /// The presets, which the date filters of custom fields offer too.
    /// </summary>
    internal static readonly IReadOnlyList<FilterPreset> PresetList =
    [
        new(Today, "Filter_Date_Today"),
        new(Last7Days, "Filter_Date_Last7Days"),
        new(Last30Days, "Filter_Date_Last30Days"),
        new(ThisYear, "Filter_Date_ThisYear"),
        new(LastYear, "Filter_Date_LastYear"),
    ];

    /// <inheritdoc />
    public override string Id => FilterId;

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_Date";

    /// <inheritdoc />
    public override int Order => 300;

    /// <inheritdoc />
    public override FilterGroup Group => FilterGroup.Dates;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.DateRange;

    /// <inheritdoc />
    public IReadOnlyList<FilterPreset> Presets => PresetList;

    /// <inheritdoc />
    public (DateTime First, DateTime Last)? DaysOf(string preset) => DaysOf(preset, time);

    /// <summary>
    /// Gets a preset's first and last day.
    /// </summary>
    /// <param name="preset">The preset's ID.</param>
    /// <param name="time">The clock and the local time zone.</param>
    /// <returns>The days, both included, or <see langword="null"/> for an unknown preset.</returns>
    internal static (DateTime First, DateTime Last)? DaysOf(string preset, TimeProvider time) =>
        Resolve(new DateRangeValue(preset, null, null), time.GetLocalNow().DateTime) is ({ } from, { } to) ? (from, to.AddDays(-1)) : null;

    /// <summary>
    /// Resolves a value to local clock times.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="today">Today's local date.</param>
    /// <returns>The start (inclusive) and end (exclusive), either open; <see langword="null"/> for an unknown preset.</returns>
    internal static (DateTime? From, DateTime? To)? Resolve(DateRangeValue value, DateTime today)
    {
        today = today.Date;
        if (string.IsNullOrWhiteSpace(value.Preset))
        {
            return (value.From?.DateTime, value.To?.DateTime);
        }

        return value.Preset switch
        {
            Today => (today, today.AddDays(1)),
            Last7Days => (today.AddDays(-6), today.AddDays(1)),
            Last30Days => (today.AddDays(-29), today.AddDays(1)),
            ThisYear => (new DateTime(today.Year, 1, 1), new DateTime(today.Year, 1, 1).AddYears(1)),
            LastYear => (new DateTime(today.Year, 1, 1).AddYears(-1), new DateTime(today.Year, 1, 1)),
            _ => null,
        };
    }

    /// <summary>
    /// Finds the instant a local clock time happens at. A time skipped by a daylight saving change maps to the instant
    /// of the change, and a repeated time to its first occurrence, so a day starts at its first instant.
    /// </summary>
    /// <param name="clock">The local clock time.</param>
    /// <param name="zone">The time zone.</param>
    /// <returns>The instant.</returns>
    internal static DateTimeOffset ToInstant(DateTime clock, TimeZoneInfo zone)
    {
        clock = DateTime.SpecifyKind(clock, DateTimeKind.Unspecified);
        TimeSpan offset;
        if (zone.IsInvalidTime(clock))
        {
            // In a gap the clocks moved forward: with the offset from before the gap, the time maps to the change.
            offset = zone.GetUtcOffset(clock.AddDays(-1));
        }
        else if (zone.IsAmbiguousTime(clock))
        {
            offset = zone.GetAmbiguousTimeOffsets(clock).Max();
        }
        else
        {
            offset = zone.GetUtcOffset(clock);
        }

        return new DateTimeOffset(clock.Ticks - offset.Ticks, TimeSpan.Zero);
    }

    /// <summary>
    /// Finds the local clock time of an instant, on the day whose range has the instant. That differs from the time
    /// zone's own conversion only when the clocks are set back across midnight: the repeated end of a day belongs to the
    /// next day then, as that day starts at its first instant (<see cref="ToInstant"/>).
    /// </summary>
    /// <param name="instant">The instant.</param>
    /// <param name="zone">The time zone.</param>
    /// <returns>The local clock time.</returns>
    internal static DateTime ToClock(DateTimeOffset instant, TimeZoneInfo zone)
    {
        var clock = TimeZoneInfo.ConvertTime(instant, zone).DateTime;
        var nextDay = clock.Date.AddDays(1);
        return instant >= ToInstant(nextDay, zone) ? nextDay : clock;
    }

    /// <summary>
    /// Builds the SQL of an item's date, which the counts by date share (MFC-868). Dates taken are stored as wall-clock
    /// milliseconds, offsets as milliseconds and other times as Unix milliseconds (D071).
    /// </summary>
    /// <param name="sql">Names the columns.</param>
    /// <returns>
    /// Whether the date is a local clock time, never null; that clock time, to compare with <see cref="WallClockMilliseconds"/>;
    /// and the instant of every other date, to compare with <see cref="ToInstant"/>.
    /// </returns>
    internal static (string IsClock, string Clock, string Instant) Expressions(IFilterSql sql)
    {
        var dateTaken = sql.TechnicalMetadata("date_taken");
        var offset = sql.TechnicalMetadata("date_taken_offset");
        return ($"{dateTaken} IS NOT NULL AND {offset} IS NULL", dateTaken, $"coalesce({dateTaken} - {offset}, {sql.MediaItem("file_modified_at")})");
    }

    /// <summary>
    /// Converts a local clock time to what the library stores for a date taken.
    /// </summary>
    /// <param name="clock">The local clock time.</param>
    /// <returns>The milliseconds.</returns>
    internal static long WallClockMilliseconds(DateTime clock) => (clock.Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond;

    /// <inheritdoc />
    protected override string? ToSql(DateRangeValue value, IFilterSql sql)
    {
        var zone = time.LocalTimeZone;
        if (Resolve(value, time.GetLocalNow().DateTime) is not { } range)
        {
            return "0";
        }

        var (from, to) = range;
        var (isClock, dateTaken, instant) = Expressions(sql);
        var clock = new List<string> { $"({isClock})" };
        var exact = new List<string> { $"NOT ({isClock})" };

        if (from is { } start)
        {
            clock.Add($"{dateTaken} >= {sql.Parameter(WallClockMilliseconds(start))}");
            exact.Add($"{instant} >= {sql.Parameter(ToInstant(start, zone).ToUnixTimeMilliseconds())}");
        }

        if (to is { } end)
        {
            clock.Add($"{dateTaken} < {sql.Parameter(WallClockMilliseconds(end))}");
            exact.Add($"{instant} < {sql.Parameter(ToInstant(end, zone).ToUnixTimeMilliseconds())}");
        }

        return $"({string.Join(" AND ", clock)}) OR ({string.Join(" AND ", exact)})";
    }
}
