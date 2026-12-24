using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Jobs;

/// <summary>
/// Tests for <see cref="ThrottlingRule"/>. The configured limits are 4 (I/O), 7 (CPU) and 2 (AI).
/// </summary>
public sealed class ThrottlingRuleTests : IDisposable
{
    private const string FullSpeed = "4/7/2";
    private const string Battery = "1/1/0";
    private const string Active = "2/3/1";

    private readonly ManualClock clock = new();
    private readonly FakePowerStatus power = new();
    private readonly FakeUserActivityMonitor activity;
    private readonly InMemorySettingsStore settings = new();
    private readonly ThrottlingRule rule;
    private int changes;

    /// <summary>
    /// Initializes a new instance of the <see cref="ThrottlingRuleTests"/> class.
    /// </summary>
    public ThrottlingRuleTests()
    {
        activity = new FakeUserActivityMonitor(clock);
        rule = new ThrottlingRule(power, activity, () => settings, clock, NullLogger<ThrottlingRule>.Instance);
        rule.Changed += (_, _) => changes++;
    }

    private string Limits => $"{rule.GetLimit(ResourcePool.Io, 4)}/{rule.GetLimit(ResourcePool.Cpu, 7)}/{rule.GetLimit(ResourcePool.Ai, 2)}";

    /// <inheritdoc />
    public void Dispose() => rule.Dispose();

    [Fact]
    public void ByDefault_NothingSlowsDown_AndNothingIsPolled()
    {
        power.Set(PowerSource.Battery);
        rule.Start();

        Assert.Equal(FullSpeed, Limits);
        Assert.Equal(0, clock.ActiveTimerCount);
        Assert.Equal(0, activity.ReadCount);
    }

    [Fact]
    public void OnBattery_SlowsDownAtOnce_AndSpeedsUpAfterSteadyMainsPower()
    {
        settings.SetValue(ThrottlingSettings.SlowDownOnBattery, true);
        rule.Start();
        Assert.Equal(FullSpeed, Limits);

        power.Set(PowerSource.Battery);
        Assert.Equal(Battery, Limits);

        power.Set(PowerSource.Mains);
        clock.Advance(ThrottlingRule.MainsDelay - TimeSpan.FromMilliseconds(1));
        Assert.Equal(Battery, Limits);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(FullSpeed, Limits);
        Assert.Equal(2, changes);
        Assert.Equal(0, clock.ActiveTimerCount);
    }

    [Fact]
    public void LoosePlug_StaysSlow_UntilMainsPowerIsSteady()
    {
        settings.SetValue(ThrottlingSettings.SlowDownOnBattery, true);
        power.Set(PowerSource.Battery);
        rule.Start();
        changes = 0;

        for (var i = 0; i < 5; i++)
        {
            power.Set(PowerSource.Mains);
            clock.Advance(TimeSpan.FromSeconds(20));
            power.Set(PowerSource.Battery);
            clock.Advance(TimeSpan.FromSeconds(20));
        }

        Assert.Equal(Battery, Limits);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void UnknownPowerSource_DoesntSlowDown()
    {
        settings.SetValue(ThrottlingSettings.SlowDownOnBattery, true);
        power.Set(PowerSource.Unknown);
        rule.Start();

        Assert.Equal(FullSpeed, Limits);
    }

    [Fact]
    public void PlatformWithoutDetection_DoesntSlowDown()
    {
        settings.SetValue(ThrottlingSettings.SlowDownOnBattery, true);
        settings.SetValue(ThrottlingSettings.SlowDownWhileActive, true);
        power.IsAvailable = false;
        activity.IsAvailable = false;
        power.Set(PowerSource.Battery);
        rule.Start();

        Assert.Equal(FullSpeed, Limits);
        Assert.Equal(0, clock.ActiveTimerCount);
    }

    [Fact]
    public void ActiveUser_SlowsDown_UntilIdle_AndAgainOnInput()
    {
        settings.SetValue(ThrottlingSettings.SlowDownWhileActive, true);
        rule.Start();
        Assert.Equal(Active, Limits);

        // Input after a minute moves the idle time on.
        clock.Advance(TimeSpan.FromMinutes(1));
        activity.Input();
        clock.Advance(TimeSpan.FromSeconds(119));
        Assert.Equal(Active, Limits);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(FullSpeed, Limits);

        activity.Input();
        clock.Advance(ThrottlingRule.InputCheckInterval);
        Assert.Equal(Active, Limits);

        // Back for a moment only: slow for the whole idle time again, not flapping.
        clock.Advance(TimeSpan.FromSeconds(110));
        Assert.Equal(Active, Limits);
    }

    [Fact]
    public void LockedSession_IsIdleAtOnce_AndActiveWhenUnlocked()
    {
        settings.SetValue(ThrottlingSettings.SlowDownWhileActive, true);
        rule.Start();

        activity.Lock();
        Assert.Equal(FullSpeed, Limits);

        activity.Unlock();
        Assert.Equal(Active, Limits);
    }

    [Fact]
    public void WakingFromSleep_CountsAsActive()
    {
        settings.SetValue(ThrottlingSettings.SlowDownWhileActive, true);
        rule.Start();
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(FullSpeed, Limits);

        activity.Wake();

        Assert.Equal(Active, Limits);
    }

    [Fact]
    public void BatteryAndActive_UseTheLowerLimits_EvenWhenLocked()
    {
        settings.SetValue(ThrottlingSettings.SlowDownOnBattery, true);
        settings.SetValue(ThrottlingSettings.SlowDownWhileActive, true);
        power.Set(PowerSource.Battery);
        rule.Start();
        Assert.Equal(Battery, Limits);

        activity.Lock();
        Assert.Equal(Battery, Limits);
    }

    [Fact]
    public void ActiveUser_NeverRaisesOrStopsALimitOfOne()
    {
        settings.SetValue(ThrottlingSettings.SlowDownWhileActive, true);
        rule.Start();

        Assert.All(Enum.GetValues<ResourcePool>(), pool => Assert.Equal(1, rule.GetLimit(pool, 1)));
    }

    [Fact]
    public void ChangedSettings_ApplyAtOnce()
    {
        power.Set(PowerSource.Battery);
        rule.Start();

        settings.SetValue(ThrottlingSettings.SlowDownOnBattery, true);
        Assert.Equal(Battery, Limits);
        settings.SetValue(ThrottlingSettings.SlowDownOnBattery, false);
        Assert.Equal(FullSpeed, Limits);

        settings.SetValue(ThrottlingSettings.SlowDownWhileActive, true);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(Active, Limits);
        settings.SetValue(ThrottlingSettings.IdleAfterMinutes, 1);
        Assert.Equal(FullSpeed, Limits);
    }

    [Fact]
    public void FullSpeedOverride_IgnoresTheSlowdowns_UntilSwitchedOff()
    {
        settings.SetValue(ThrottlingSettings.SlowDownOnBattery, true);
        power.Set(PowerSource.Battery);
        rule.Start();
        changes = 0;
        var overrideChanges = 0;
        rule.FullSpeedChanged += (_, _) => overrideChanges++;

        rule.IsFullSpeed = true;
        rule.IsFullSpeed = true;
        Assert.Equal(FullSpeed, Limits);

        rule.IsFullSpeed = false;
        Assert.Equal(Battery, Limits);
        Assert.Equal(2, changes);
        Assert.Equal(2, overrideChanges);
    }

    [Fact]
    public void Stop_StopsWatching_AndStartReadsTheConditionsAgain()
    {
        settings.SetValue(ThrottlingSettings.SlowDownOnBattery, true);
        settings.SetValue(ThrottlingSettings.SlowDownWhileActive, true);
        rule.Start();

        rule.Stop();
        Assert.False(power.HasListeners);
        Assert.Equal(0, clock.ActiveTimerCount);
        Assert.Equal(FullSpeed, Limits);

        power.Set(PowerSource.Battery);
        rule.Start();
        Assert.Equal(Battery, Limits);
    }
}
