using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

namespace MediaFileClassifier.UseCases.Tests.Libraries;

/// <summary>
/// When an automatic backup is due and may start (MFC-368).
/// </summary>
public sealed class ScheduledBackupTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 31, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Moment = TimeSpan.FromSeconds(1);

    private readonly ManualClock clock = new(Now);

    [Theory]
    [InlineData(BackupInterval.Daily, "2026-04-01")]
    [InlineData(BackupInterval.Weekly, "2026-04-07")]
    [InlineData(BackupInterval.Monthly, "2026-04-30")]
    public void Schedule_IsDue_WhenTheIntervalHasPassed(BackupInterval interval, string day)
    {
        var due = DateTimeOffset.Parse(day + "T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(due, BackupSchedule.NextAt(interval, Now, Now));
        Assert.False(BackupSchedule.IsOverdue(interval, Now, due - Moment));
        Assert.True(BackupSchedule.IsOverdue(interval, Now, due));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1000)]
    public void Schedule_Off_IsNeverDue(int? lastDays)
    {
        DateTimeOffset? last = lastDays is { } days ? Now.AddDays(days) : null;

        Assert.Null(BackupSchedule.NextAt(BackupInterval.Off, last, Now));
        Assert.False(BackupSchedule.IsOverdue(BackupInterval.Off, last, Now));
    }

    [Fact]
    public void Schedule_NoBackupYet_IsDue() => Assert.True(BackupSchedule.IsOverdue(BackupInterval.Monthly, null, Now));

    [Fact]
    public void Schedule_ClockSetBack_IsDue_WhenTheLastBackupIsMoreThanADayAhead()
    {
        Assert.False(BackupSchedule.IsOverdue(BackupInterval.Daily, Now.AddDays(1), Now));
        Assert.True(BackupSchedule.IsOverdue(BackupInterval.Monthly, Now.AddDays(1) + Moment, Now));
    }

    [Fact]
    public void Timing_StartsFiveMinutesAfterOpening_AndAgainAfterARestart()
    {
        var timing = new AutomaticBackupTiming(clock);
        clock.Advance(AutomaticBackupTiming.DefaultStartDelay - Moment);
        Assert.False(MayStart(timing));
        clock.Advance(Moment);
        Assert.True(MayStart(timing));
        Assert.False(timing.MayStart(BackupInterval.Daily, clock.GetUtcNow()));

        timing.Restart();

        Assert.False(MayStart(timing));
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(MayStart(timing));
    }

    [Theory]
    [InlineData(AutomaticBackupOutcome.Failed)]
    [InlineData(AutomaticBackupOutcome.Cancelled)]
    public void Timing_AfterAFailureOrACancel_WaitsADay_OrForTheNextOpening(AutomaticBackupOutcome outcome)
    {
        var timing = ReadyTiming();
        timing.Ended(outcome);
        clock.Advance(TimeSpan.FromDays(1) - Moment);
        Assert.False(MayStart(timing));
        clock.Advance(Moment);
        Assert.True(MayStart(timing));

        timing.Ended(outcome);
        timing.Restart();
        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.True(MayStart(timing));
    }

    [Fact]
    public void Timing_ABackupWhoseTimeCouldntBeRemembered_IsNotMadeAgainAtOnce()
    {
        var timing = ReadyTiming();

        timing.Ended(AutomaticBackupOutcome.Made);

        clock.Advance(TimeSpan.FromHours(11));
        Assert.False(MayStart(timing));
        clock.Advance(TimeSpan.FromHours(1));
        Assert.True(MayStart(timing));
    }

    [Fact]
    public void Timing_MissingDrive_IsLookedForEveryFiveMinutes_AndTheBackupStartsWhenItsBack()
    {
        var timing = ReadyTiming();
        timing.Ended(AutomaticBackupOutcome.Failed);
        Assert.False(timing.ShouldCheckDrive);
        timing.DriveChecked(connected: false);
        for (var look = 0; look < 2; look++)
        {
            clock.Advance(TimeSpan.FromMinutes(5) - Moment);
            Assert.False(timing.ShouldCheckDrive);
            clock.Advance(Moment);
            Assert.True(timing.ShouldCheckDrive);
            timing.DriveChecked(connected: false);
        }

        Assert.False(MayStart(timing));
        timing.DriveChecked(connected: true);

        Assert.True(MayStart(timing));
        Assert.False(timing.ShouldCheckDrive);
    }

    [Fact]
    public void Timing_DriveThereAllAlong_KeepsTheRetryDelay()
    {
        var timing = ReadyTiming();
        timing.Ended(AutomaticBackupOutcome.Failed);

        timing.DriveChecked(connected: true);

        Assert.False(MayStart(timing));
        Assert.False(timing.ShouldCheckDrive);
    }

    private static bool MayStart(AutomaticBackupTiming timing) => timing.MayStart(BackupInterval.Daily, null);

    private AutomaticBackupTiming ReadyTiming()
    {
        var timing = new AutomaticBackupTiming(clock);
        clock.Advance(AutomaticBackupTiming.DefaultStartDelay);
        return timing;
    }
}
