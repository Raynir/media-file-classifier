using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Infrastructure.Tests.TestSupport;

/// <summary>
/// Tests for <see cref="ManualClock"/>.
/// </summary>
public sealed class ManualClockTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Advance_FiresDueTimersInOrderAndLeavesLaterOnes()
    {
        var clock = new ManualClock(Start);
        var fired = new List<string>();
        using var late = clock.CreateTimer(_ => fired.Add("late"), null, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);
        using var second = clock.CreateTimer(_ => fired.Add($"second at {clock.GetUtcNow() - Start}"), null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
        using var first = clock.CreateTimer(_ => fired.Add($"first at {clock.GetUtcNow() - Start}"), null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);

        clock.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(["first at 00:00:01", "second at 00:00:02"], fired);
        Assert.Equal(Start.AddSeconds(5), clock.GetUtcNow());
        Assert.Equal(1, clock.ActiveTimerCount);
    }

    [Fact]
    public void Advance_PeriodicTimer_FiresOncePerPeriod()
    {
        var clock = new ManualClock();
        var count = 0;
        using var timer = clock.CreateTimer(_ => count++, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        clock.Advance(TimeSpan.FromSeconds(3.5));

        Assert.Equal(3, count);
    }

    [Fact]
    public async Task Delay_CompletesOnlyWhenAdvancedPast()
    {
        var clock = new ManualClock();

        // The delay arms its timer on another thread, as product code does: wait for it before advancing.
        var delay = Task.Run(() => Task.Delay(TimeSpan.FromMinutes(1), clock, Token), Token);
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 1, () => $"the delay to arm its timer; {clock.ActiveTimerCount} armed");
        clock.Advance(TimeSpan.FromSeconds(59));
        var early = delay.IsCompleted;
        clock.Advance(TimeSpan.FromSeconds(1));
        await delay;

        Assert.False(early);
        Assert.Equal(0, clock.ActiveTimerCount);
    }

    [Fact]
    public void Dispose_StopsTimerAndRefusesChange()
    {
        var clock = new ManualClock();
        var fired = false;
        var timer = clock.CreateTimer(_ => fired = true, null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);

        timer.Dispose();
        clock.Advance(TimeSpan.FromSeconds(2));

        Assert.False(fired);
        Assert.False(timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
        Assert.Equal(0, clock.ActiveTimerCount);
    }

    [Fact]
    public void GetElapsedTime_FollowsFakeTime()
    {
        var clock = new ManualClock();
        var started = clock.GetTimestamp();

        clock.Advance(TimeSpan.FromMilliseconds(1500));

        Assert.Equal(TimeSpan.FromMilliseconds(1500), clock.GetElapsedTime(started));
    }

    [Fact]
    public void Tick_MovesOneSecondAndReturnsNewTime()
    {
        var clock = new ManualClock(Start);

        Assert.Equal(Start.AddSeconds(1), clock.Tick());
        Assert.Equal(Start.AddSeconds(2), clock.Tick());
        Assert.Equal(Start.AddSeconds(2), clock.GetUtcNow());
    }
}
