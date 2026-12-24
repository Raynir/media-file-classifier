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
/// Tests for <see cref="ProcessingLimiter"/>.
/// </summary>
public sealed class ProcessingLimiterTests : IDisposable
{
    private static readonly ProcessingLimitState FullSpeed = ProcessingLimitState.FullSpeed;
    private static readonly ProcessingLimitState SlowOnBattery = new(ProcessingLevel.SlowDown, ProcessingLimitReason.Battery);
    private static readonly ProcessingLimitState SlowInUse = new(ProcessingLevel.SlowDown, ProcessingLimitReason.InUse);
    private static readonly TimeSpan Millisecond = TimeSpan.FromMilliseconds(1);

    private readonly ManualClock clock = new();
    private readonly FakePowerStatus power = new();
    private readonly FakeFullScreenMonitor fullScreen = new();
    private readonly FakeUserActivityMonitor activity;
    private readonly InMemorySettingsStore settings = new();
    private readonly ProcessingLimiter limiter;
    private readonly List<ProcessingLimitState> changes = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessingLimiterTests"/> class.
    /// </summary>
    public ProcessingLimiterTests()
    {
        activity = new FakeUserActivityMonitor(clock);
        limiter = new ProcessingLimiter(power, activity, fullScreen, () => settings, clock, NullLogger<ProcessingLimiter>.Instance);
        limiter.Changed += (_, _) => changes.Add(limiter.Current);
    }

    /// <inheritdoc />
    public void Dispose() => limiter.Dispose();

    [Fact]
    public void ByDefault_BatterySlowsDown_AndUsingTheComputerDoesnt()
    {
        limiter.Start();
        Assert.Equal(FullSpeed, limiter.Current);

        power.Set(PowerSource.Battery);

        Assert.Equal(SlowOnBattery, limiter.Current);
        Assert.Equal(0, clock.ActiveTimerCount);
        Assert.Equal(0, activity.ReadCount);
        Assert.Equal(FullSpeedDelay.FiveMinutes, settings.Get(ThrottlingSettings.FullSpeedAfter));
    }

    [Fact]
    public void AfterBattery_FullSpeedReturnsAfterSteadyMainsPower()
    {
        limiter.Start();
        power.Set(PowerSource.Battery);

        power.Set(PowerSource.Mains);
        clock.Advance(ProcessingLimiter.MainsDelay - Millisecond);
        Assert.Equal(SlowOnBattery, limiter.Current);

        // A loose plug starts the delay again.
        power.Set(PowerSource.Battery);
        power.Set(PowerSource.Mains);
        clock.Advance(ProcessingLimiter.MainsDelay - Millisecond);
        Assert.Equal(SlowOnBattery, limiter.Current);

        clock.Advance(Millisecond);
        Assert.Equal([SlowOnBattery, FullSpeed], changes);
        Assert.Equal(0, clock.ActiveTimerCount);
    }

    [Fact]
    public void UnknownPowerSource_CountsAsMainsPower()
    {
        power.Set(PowerSource.Unknown);
        limiter.Start();

        Assert.Equal(FullSpeed, limiter.Current);
    }

    [Fact]
    public void PlatformWithoutDetection_NeverLimits()
    {
        settings.SetValue(ThrottlingSettings.WhileInUse, ProcessingLevel.PauseAi);
        power.Set(PowerSource.Battery);
        power.IsAvailable = false;
        activity.IsAvailable = false;
        fullScreen.IsAvailable = false;
        fullScreen.IsFullScreen = true;

        limiter.Start();

        Assert.Equal(FullSpeed, limiter.Current);
        Assert.Equal(0, clock.ActiveTimerCount);
    }

    [Theory]
    [InlineData(FullSpeedDelay.OneMinute, 1)]
    [InlineData(FullSpeedDelay.FiveMinutes, 5)]
    [InlineData(FullSpeedDelay.TenMinutes, 10)]
    [InlineData(FullSpeedDelay.ThirtyMinutes, 30)]
    public void Input_LimitsUntilTheChosenDelay_AndAgainOnNewInput(FullSpeedDelay delay, int minutes)
    {
        settings.SetValue(ThrottlingSettings.WhileInUse, ProcessingLevel.SlowDown);
        settings.SetValue(ThrottlingSettings.FullSpeedAfter, delay);
        limiter.Start();
        Assert.Equal(SlowInUse, limiter.Current);

        clock.Advance(TimeSpan.FromMinutes(minutes) - Millisecond);
        Assert.Equal(SlowInUse, limiter.Current);
        clock.Advance(Millisecond);
        Assert.Equal(FullSpeed, limiter.Current);

        activity.Input();
        clock.Advance(ProcessingLimiter.CheckInterval);
        Assert.Equal(SlowInUse, limiter.Current);
    }

    [Fact]
    public void FullScreenApp_LimitsWhileItsThere_AndForTheDelayAfterIt()
    {
        settings.SetValue(ThrottlingSettings.WhileInUse, ProcessingLevel.SlowDown);
        fullScreen.IsFullScreen = true;
        limiter.Start();

        // A film: no input for much longer than the delay.
        clock.Advance(TimeSpan.FromMinutes(90));
        Assert.Equal(SlowInUse, limiter.Current);

        fullScreen.IsFullScreen = false;
        clock.Advance(TimeSpan.FromMinutes(5) - ProcessingLimiter.CheckInterval);
        Assert.Equal(SlowInUse, limiter.Current);
        clock.Advance(ProcessingLimiter.CheckInterval);
        Assert.Equal(FullSpeed, limiter.Current);
    }

    [Theory]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, true, true)]
    [InlineData(false, false, true, true)] // Not a valid choice: both count.
    public void OnlyWhatIsTicked_CountsAsUsing(bool inputTicked, bool fullScreenTicked, bool inputLimits, bool fullScreenLimits)
    {
        settings.SetValue(ThrottlingSettings.WhileInUse, ProcessingLevel.SlowDown);
        settings.SetValue(ThrottlingSettings.InputCounts, inputTicked);
        settings.SetValue(ThrottlingSettings.FullScreenCounts, fullScreenTicked);

        limiter.Start();
        Assert.Equal(inputLimits ? SlowInUse : FullSpeed, limiter.Current);

        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(FullSpeed, limiter.Current);

        fullScreen.IsFullScreen = true;
        clock.Advance(ProcessingLimiter.CheckInterval);
        Assert.Equal(fullScreenLimits ? SlowInUse : FullSpeed, limiter.Current);
    }

    [Fact]
    public void LockedSession_IsIdleAtOnce_AlsoAfterFullScreen_AndInUseWhenUnlocked()
    {
        settings.SetValue(ThrottlingSettings.WhileInUse, ProcessingLevel.SlowDown);
        fullScreen.IsFullScreen = true;
        limiter.Start();

        activity.Lock();
        Assert.Equal(FullSpeed, limiter.Current);
        Assert.Equal(0, clock.ActiveTimerCount);

        activity.Unlock();
        Assert.Equal(SlowInUse, limiter.Current);
    }

    [Fact]
    public void WakingFromSleep_CountsAsInput()
    {
        settings.SetValue(ThrottlingSettings.WhileInUse, ProcessingLevel.SlowDown);
        limiter.Start();
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(FullSpeed, limiter.Current);

        activity.Wake();

        Assert.Equal(SlowInUse, limiter.Current);
    }

    [Theory]
    [InlineData(ProcessingLevel.SlowDown, ProcessingLevel.PauseAi, ProcessingLevel.PauseAi, ProcessingLimitReason.InUse)]
    [InlineData(ProcessingLevel.PauseAi, ProcessingLevel.SlowDown, ProcessingLevel.PauseAi, ProcessingLimitReason.Battery)]
    [InlineData(ProcessingLevel.SlowDown, ProcessingLevel.SlowDown, ProcessingLevel.SlowDown, ProcessingLimitReason.Battery)]
    [InlineData(ProcessingLevel.FullSpeed, ProcessingLevel.SlowDown, ProcessingLevel.SlowDown, ProcessingLimitReason.InUse)]
    public void SeveralLimits_TheStrictestWins_AndBatteryIsTheReasonOfEqualOnes(
        ProcessingLevel battery, ProcessingLevel inUse, ProcessingLevel level, ProcessingLimitReason reason)
    {
        settings.SetValue(ThrottlingSettings.OnBattery, battery);
        settings.SetValue(ThrottlingSettings.WhileInUse, inUse);
        power.Set(PowerSource.Battery);

        limiter.Start();

        Assert.Equal(new ProcessingLimitState(level, reason), limiter.Current);
    }

    [Fact]
    public void ChangedSettings_ApplyAtOnce()
    {
        power.Set(PowerSource.Battery);
        limiter.Start();

        settings.SetValue(ThrottlingSettings.OnBattery, ProcessingLevel.PauseAi);
        Assert.Equal(new ProcessingLimitState(ProcessingLevel.PauseAi, ProcessingLimitReason.Battery), limiter.Current);

        settings.SetValue(ThrottlingSettings.OnBattery, ProcessingLevel.FullSpeed);
        Assert.Equal(FullSpeed, limiter.Current);

        settings.SetValue(ThrottlingSettings.WhileInUse, ProcessingLevel.SlowDown);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(SlowInUse, limiter.Current);
        settings.SetValue(ThrottlingSettings.FullSpeedAfter, FullSpeedDelay.OneMinute);
        Assert.Equal(FullSpeed, limiter.Current);
    }

    [Fact]
    public void IgnoreLimits_IsFullSpeed_WhateverChanges_UntilTheLimitsAreUsedAgain()
    {
        power.Set(PowerSource.Battery);
        limiter.Start();
        changes.Clear();
        var ignoring = FullSpeed with { IsIgnored = true };

        limiter.IgnoreLimits();
        limiter.IgnoreLimits();
        settings.SetValue(ThrottlingSettings.WhileInUse, ProcessingLevel.PauseAi);
        Assert.Equal(ignoring, limiter.Current);

        limiter.UseLimitsAgain();
        Assert.Equal([ignoring, new ProcessingLimitState(ProcessingLevel.PauseAi, ProcessingLimitReason.InUse)], changes);
    }

    [Fact]
    public void WakeUp_IsForwarded_WhileALibraryIsOpen()
    {
        var resumed = 0;
        limiter.Resumed += (_, _) => resumed++;
        limiter.Start();
        power.Wake();
        limiter.Stop();
        power.Wake();

        Assert.Equal(1, resumed);
    }

    [Fact]
    public void Stop_StopsWatching_AndTheLimitsAreNoLongerIgnored()
    {
        settings.SetValue(ThrottlingSettings.WhileInUse, ProcessingLevel.SlowDown);
        power.Set(PowerSource.Battery);
        limiter.IgnoreLimits();
        Assert.Equal(FullSpeed, limiter.Current);
        limiter.Start();
        Assert.Equal(SlowOnBattery, limiter.Current);
        limiter.IgnoreLimits();

        limiter.Stop();
        Assert.Equal(FullSpeed, limiter.Current);
        Assert.Equal(FullSpeed, changes[^1]);
        Assert.False(power.HasListeners);
        Assert.Equal(0, clock.ActiveTimerCount);

        limiter.Start();
        Assert.Equal(SlowOnBattery, limiter.Current);
    }
}
