using System.Globalization;
using MediaFileClassifier.Infrastructure.Jobs;

namespace MediaFileClassifier.Infrastructure.Tests.Jobs;

/// <summary>
/// Tests for <see cref="DailyHours"/> (E05-S06-T03).
/// </summary>
public sealed class DailyHoursTests
{
    /// <summary>
    /// Central European time: in 2027 the clock goes from 02:00 to 03:00 on 28 March, and from 03:00 to 02:00 on 31 October.
    /// </summary>
    internal static readonly TimeZoneInfo Europe = TimeZoneInfo.CreateCustomTimeZone(
        "Test Europe",
        TimeSpan.FromHours(1),
        "Test Europe",
        "Test standard",
        "Test daylight",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                DateTime.MinValue.Date,
                DateTime.MaxValue.Date,
                TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday)),
        ]);

    [Theory]
    [InlineData("22:00", "07:00", "21:59:59", false)]
    [InlineData("22:00", "07:00", "22:00:00", true)]
    [InlineData("22:00", "07:00", "00:00:00", true)]
    [InlineData("22:00", "07:00", "06:59:59", true)]
    [InlineData("22:00", "07:00", "07:00:00", false)]
    [InlineData("09:00", "17:00", "08:59:59", false)]
    [InlineData("09:00", "17:00", "09:00:00", true)]
    [InlineData("09:00", "17:00", "17:00:00", false)]
    [InlineData("22:00", "00:00", "23:59:59", true)]
    [InlineData("22:00", "00:00", "00:00:00", false)]
    [InlineData("22:00", "22:00", "22:00:00", true)]
    [InlineData("22:00", "22:00", "12:00:00", true)]
    public void Contains_IncludesTheStartAndNotTheEnd_AlsoAcrossMidnight(string from, string to, string time, bool expected) =>
        Assert.Equal(expected, Hours(from, to).Contains(Utc($"2027-06-01 {time}"), TimeZoneInfo.Utc));

    // Times are in UTC; Central Europe is 1 hour ahead in winter and 2 in summer.
    [Theory]
    [InlineData("22:00", "07:00", "2027-01-10 12:00:30", "2027-01-10 21:00")]
    [InlineData("22:00", "07:00", "2027-01-10 21:00", "2027-01-11 06:00")]
    [InlineData("22:00", "07:00", "2027-07-10 12:00", "2027-07-10 20:00")]
    [InlineData("22:00", "07:00", "2027-03-27 21:00", "2027-03-28 05:00")] // The night has 8 hours.
    [InlineData("22:00", "07:00", "2027-10-30 20:00", "2027-10-31 06:00")] // The night has 10 hours.
    [InlineData("02:30", "06:00", "2027-03-27 12:00", "2027-03-28 01:00")] // The start is skipped: the clock shows 03:00.
    [InlineData("02:10", "02:40", "2027-03-27 12:00", "2027-03-29 00:10")] // The whole window is skipped.
    [InlineData("22:00", "02:30", "2027-10-30 21:00", "2027-10-31 00:30")] // The first 02:30.
    [InlineData("22:00", "02:30", "2027-10-31 00:30", "2027-10-31 01:00")] // The second 02:00.
    [InlineData("22:00", "02:30", "2027-10-31 01:00", "2027-10-31 01:30")] // The second 02:30.
    public void GetNextChange_FollowsTheLocalClock(string from, string to, string after, string expected) =>
        Assert.Equal(Utc(expected), Hours(from, to).GetNextChange(Utc(after), Europe));

    [Fact]
    public void GetNextChange_OfEqualTimes_IsNever() =>
        Assert.Null(Hours("22:00", "22:00").GetNextChange(Utc("2027-01-10 12:00"), Europe));

    private static DailyHours Hours(string from, string to) =>
        new(TimeOnly.Parse(from, CultureInfo.InvariantCulture), TimeOnly.Parse(to, CultureInfo.InvariantCulture));

    private static DateTimeOffset Utc(string time) =>
        DateTimeOffset.Parse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}
