namespace MediaFileClassifier.Infrastructure.Jobs;

/// <summary>
/// Hours of every day on the local clock (MFC-618). They follow what the clock on the wall shows, also when it goes
/// forward or back: an hour that comes twice counts twice, and one that's skipped doesn't count.
/// </summary>
/// <param name="From">The first minute.</param>
/// <param name="To">
/// The minute after the last one: on the next day if earlier than <paramref name="From"/>, and the whole day if equal.
/// </param>
internal readonly record struct DailyHours(TimeOnly From, TimeOnly To)
{
    // Two days and a bit: a clock change can skip the hours of one day.
    private const int MinutesAhead = 50 * 60;

    /// <summary>
    /// Gets whether a time is within the hours.
    /// </summary>
    /// <param name="time">The time.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns><see langword="true"/> if it is.</returns>
    public bool Contains(DateTimeOffset time, TimeZoneInfo zone)
    {
        var local = TimeOnly.FromTimeSpan(TimeZoneInfo.ConvertTime(time, zone).TimeOfDay);

        // IsBetween handles midnight, and takes equal times as no time at all.
        return From == To || local.IsBetween(From, To);
    }

    /// <summary>
    /// Gets when the hours next start or end.
    /// </summary>
    /// <param name="after">The time to look from.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>The first moment on the other side, in UTC, or <see langword="null"/> if there's none.</returns>
    public DateTimeOffset? GetNextChange(DateTimeOffset after, TimeZoneInfo zone)
    {
        if (From == To)
        {
            return null;
        }

        // Both the hours and clock changes fall on whole minutes, so trying each minute covers every clock change.
        var contains = Contains(after, zone);
        var minute = new DateTimeOffset(after.UtcTicks - (after.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero);
        for (var i = 0; i < MinutesAhead; i++)
        {
            minute = minute.AddMinutes(1);
            if (Contains(minute, zone) != contains)
            {
                return minute;
            }
        }

        return null;
    }
}
