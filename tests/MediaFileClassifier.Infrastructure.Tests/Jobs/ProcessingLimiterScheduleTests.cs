using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Jobs;

/// <summary>
/// Tests for the schedule of <see cref="ProcessingLimiter"/> (E05-S06-T03). The hours are 22:00 to 07:00, and the clock
/// starts at 12:00.
/// </summary>
public sealed class ProcessingLimiterScheduleTests : IDisposable
{
    private static readonly ProcessingLimitState FullSpeed = ProcessingLimitState.FullSpeed;
    private static readonly DateTimeOffset Noon = new(2027, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Millisecond = TimeSpan.FromMilliseconds(1);

    private readonly ManualClock clock = new(Noon, TimeZoneInfo.Utc);
    private readonly FakePowerStatus power = new();
    private readonly FakeUserActivityMonitor activity;
    private readonly InMemorySettingsStore settings = new();
    private readonly ProcessingLimiter limiter;
    private readonly List<ProcessingLimitState> changes = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessingLimiterScheduleTests"/> class.
    /// </summary>
    public ProcessingLimiterScheduleTests()
    {
        activity = new FakeUserActivityMonitor(clock);
        limiter = new ProcessingLimiter(power, activity, new FakeFullScreenMonitor(), () => settings, clock, NullLogger<ProcessingLimiter>.Instance);
        limiter.Changed += (_, _) => changes.Add(limiter.Current);
    }

    /// <inheritdoc />
    public void Dispose() => limiter.Dispose();

    [Fact]
    public void ByDefault_ThereIsNoSchedule()
    {
        limiter.Start();

        Assert.Equal(FullSpeed, limiter.Current);
        Assert.Equal(0, clock.ActiveTimerCount);
        Assert.Equal(new TimeOnly(22, 0), settings.Get(ThrottlingSettings.ScheduleFrom));
        Assert.Equal(new TimeOnly(7, 0), settings.Get(ThrottlingSettings.ScheduleTo));
    }

    [Fact]
    public void Hours_StartAndEndOnTime_EveryDay()
    {
        StartWithSchedule();
        Assert.Equal([Waits(Noon.AddHours(10))], changes);

        clock.Advance(TimeSpan.FromHours(10) - Millisecond);
        Assert.Single(changes);
        clock.Advance(Millisecond);
        Assert.Equal(FullSpeed, limiter.Current);

        clock.Advance(TimeSpan.FromHours(9) - Millisecond);
        Assert.Equal(FullSpeed, limiter.Current);
        clock.Advance(Millisecond);
        Assert.Equal(Waits(Noon.AddHours(34)), limiter.Current);

        clock.Advance(TimeSpan.FromHours(15));
        Assert.Equal([Waits(Noon.AddHours(10)), FullSpeed, Waits(Noon.AddHours(34)), FullSpeed], changes);
    }

    [Fact]
    public void ChangedSettings_ApplyAtOnce_AlsoInTheMiddleOfTheHours()
    {
        StartWithSchedule();

        settings.SetValue(ThrottlingSettings.ScheduleFrom, new TimeOnly(11, 30));
        Assert.Equal(FullSpeed, limiter.Current);
        settings.SetValue(ThrottlingSettings.ScheduleTo, new TimeOnly(11, 45));
        Assert.Equal(Waits(Noon.AddHours(23.5)), limiter.Current);
        settings.SetValue(ThrottlingSettings.ScheduleOn, false);

        Assert.Equal(FullSpeed, limiter.Current);
        Assert.Equal(0, clock.ActiveTimerCount);
    }

    [Fact]
    public void EqualTimes_LimitNothing()
    {
        settings.SetValue(ThrottlingSettings.ScheduleTo, new TimeOnly(22, 0));
        StartWithSchedule();

        clock.Advance(TimeSpan.FromDays(1));

        Assert.Empty(changes);
    }

    [Theory]
    [InlineData(11, true)]
    [InlineData(-6, true)]
    [InlineData(3, false)]
    public void ChangedClock_IsNoticedWithinAMinute(int hours, bool runs)
    {
        StartWithSchedule();

        clock.ShiftWallClock(TimeSpan.FromHours(hours));
        clock.Advance(ProcessingLimiter.ClockCheckInterval);

        // 22:00 of the same day, whatever the clock was set to.
        Assert.Equal(runs ? FullSpeed : Waits(Noon.AddHours(10)), limiter.Current);
    }

    [Fact]
    public void ChangedTimeZone_IsNoticedWithinAMinute()
    {
        StartWithSchedule();

        // 15:00 there, so the hours start in 7 hours.
        clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test+3", TimeSpan.FromHours(3), "Test+3", "Test+3"));
        clock.Advance(ProcessingLimiter.ClockCheckInterval);
        Assert.Equal(Waits(Noon.AddHours(7)), limiter.Current);

        // 23:01 there.
        clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test+11", TimeSpan.FromHours(11), "Test+11", "Test+11"));
        clock.Advance(ProcessingLimiter.ClockCheckInterval);
        Assert.Equal(FullSpeed, limiter.Current);
    }

    [Fact]
    public void RepeatedHour_CountsTwice()
    {
        // 31 October 2027, 02:00 in summer time; an hour later it's 02:00 again.
        var two = new DateTimeOffset(2027, 10, 31, 0, 0, 0, TimeSpan.Zero);
        clock.ShiftWallClock(two - Noon);
        clock.SetLocalTimeZone(DailyHoursTests.Europe);
        settings.SetValue(ThrottlingSettings.ScheduleTo, new TimeOnly(2, 30));
        StartWithSchedule();

        clock.Advance(TimeSpan.FromHours(2));

        // The next start is 22:00 in winter time.
        Assert.Equal([Waits(two.AddHours(1)), FullSpeed, Waits(two.AddHours(21))], changes);
    }

    [Theory]
    [InlineData(12, true)]
    [InlineData(20, false)]
    public void WakingFromSleep_ReadsTheClockAtOnce(int hoursAsleep, bool runs)
    {
        StartWithSchedule();

        // No timer fires during sleep.
        clock.ShiftWallClock(TimeSpan.FromHours(hoursAsleep));
        power.Wake();

        Assert.Equal(runs ? FullSpeed : Waits(Noon.AddHours(34)), limiter.Current);
    }

    [Fact]
    public void FallingAsleepInTheHours_AndWakingAfterThem_HoldsAi()
    {
        clock.ShiftWallClock(TimeSpan.FromHours(11));
        StartWithSchedule();
        Assert.Equal(FullSpeed, limiter.Current);

        clock.ShiftWallClock(TimeSpan.FromHours(10));
        power.Wake();

        Assert.Equal(Waits(Noon.AddHours(34)), limiter.Current);
    }

    [Theory]
    [InlineData(ProcessingLevel.FullSpeed, true)]
    [InlineData(ProcessingLevel.SlowDown, false)]
    [InlineData(ProcessingLevel.PauseAi, false)]
    public void OnBattery_TheScheduleIsTheReason_AndFilesFollowTheBattery(ProcessingLevel onBattery, bool filesAtFullSpeed)
    {
        settings.SetValue(ThrottlingSettings.OnBattery, onBattery);
        power.Set(PowerSource.Battery);
        StartWithSchedule();
        Assert.Equal(Waits(Noon.AddHours(10)) with { FilesAtFullSpeed = filesAtFullSpeed }, limiter.Current);

        // In the hours, the battery is the only limit.
        clock.Advance(TimeSpan.FromHours(10));
        Assert.Equal(
            onBattery == ProcessingLevel.FullSpeed ? FullSpeed : new ProcessingLimitState(onBattery, ProcessingLimitReason.Battery),
            limiter.Current);
    }

    [Fact]
    public void InUse_FilesSlowDown_UntilTheComputerIsIdle()
    {
        settings.SetValue(ThrottlingSettings.WhileInUse, ProcessingLevel.SlowDown);
        activity.Input();
        StartWithSchedule();
        var waits = Waits(Noon.AddHours(10));
        Assert.Equal(waits with { FilesAtFullSpeed = false }, limiter.Current);

        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(waits, limiter.Current);
    }

    [Fact]
    public void IgnoreLimits_CoversTheSchedule_AlsoWhenTheHoursStartAndEnd()
    {
        StartWithSchedule();
        limiter.IgnoreLimits();
        var ignored = FullSpeed with { IsIgnored = true };
        Assert.Equal(ignored, limiter.Current);

        clock.Advance(TimeSpan.FromHours(20));
        Assert.Equal([Waits(Noon.AddHours(10)), ignored], changes);

        limiter.UseLimitsAgain();
        Assert.Equal(Waits(Noon.AddHours(34)), limiter.Current);
    }

    [Fact]
    public void Stop_ForgetsTheSchedule_AndStartReadsItAgain()
    {
        StartWithSchedule();

        limiter.Stop();
        Assert.Equal(FullSpeed, limiter.Current);
        Assert.Equal(0, clock.ActiveTimerCount);

        limiter.Start();
        Assert.Equal(Waits(Noon.AddHours(10)), limiter.Current);
    }

    private static ProcessingLimitState Waits(DateTimeOffset until) =>
        new(ProcessingLevel.PauseAi, ProcessingLimitReason.Schedule, Until: until, FilesAtFullSpeed: true);

    private void StartWithSchedule()
    {
        settings.SetValue(ThrottlingSettings.ScheduleOn, true);
        limiter.Start();
    }
}
