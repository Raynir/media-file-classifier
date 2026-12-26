using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Infrastructure.Tests.TestSupport;

/// <summary>
/// Tests for <see cref="TestWait"/>.
/// </summary>
public sealed class TestWaitTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(100);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UntilAsync_ConditionSetOnAnotherThread_Returns()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = false;
        var worker = Task.Run(
            async () =>
            {
                await gate.Task;
                Volatile.Write(ref done, true);
            },
            Token);

        gate.SetResult();
        await TestWait.UntilAsync(() => Volatile.Read(ref done), () => "the worker to finish");
        await worker;
    }

    [Fact]
    public async Task UntilAsync_NeverHolds_ThrowsWithLastState()
    {
        var calls = 0;

        var error = await Assert.ThrowsAsync<TimeoutException>(() => TestWait.UntilAsync(() => ++calls < 0, () => $"never; {calls} checks", Short));

        Assert.Contains("waiting for never; ", error.Message, StringComparison.Ordinal);
        Assert.Contains($"{calls} checks", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UntilAsync_Value_ReturnsFirstMatchAndDescribesLastOnTimeout()
    {
        var reads = 0;

        var value = await TestWait.UntilAsync(_ => Task.FromResult(++reads), read => read >= 3, read => $"3 reads, saw {read}");
        var error = await Assert.ThrowsAsync<TimeoutException>(() => TestWait.UntilAsync(_ => Task.FromResult("idle"), state => state == "busy", state => $"busy; it's {state}", Short));

        Assert.Equal(3, value);
        Assert.EndsWith("waiting for busy; it's idle", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UntilAsync_RestartOnChange_MovingValueOutlivesTimeoutAndStallFails()
    {
        // Each read returns a new value, so only a stall counts against the timeout: this wait runs past it.
        var clock = new ManualClock();
        var reads = 0;
        var moving = TestWait.UntilAsync(
            _ => Task.FromResult(++reads),
            _ => clock.GetElapsedTime(0) > TestWait.Scale(Short) * 1.5,
            read => $"time to pass; {read} reads",
            Short,
            restartOnChange: true,
            clock);
        await AdvanceUntilDoneAsync(clock, moving);
        await moving;

        var error = await Assert.ThrowsAsync<TimeoutException>(() => TestWait.UntilAsync(_ => Task.FromResult(7), read => read == 0, read => $"0 pending, saw {read}", Short, restartOnChange: true));

        Assert.Contains("without a change", error.Message, StringComparison.Ordinal);
        Assert.EndsWith("0 pending, saw 7", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Scale_OnCi_MultipliesTimeout()
    {
        Assert.Equal(TestWait.OnCi ? TimeSpan.FromSeconds(30 * TestWait.CiMultiplier) : TimeSpan.FromSeconds(30), TestWait.Scale(TestWait.DefaultTimeout));
    }

    [Fact]
    public async Task UntilAsync_ProbeThatNeverReturns_TimesOutWithoutAValue()
    {
        var error = await Assert.ThrowsAsync<TimeoutException>(() => TestWait.UntilAsync<int>(
            async token =>
            {
                await TestWait.NeverAsync(token);
                return 0;
            },
            _ => false,
            value => $"never {value}",
            Short));

        Assert.Contains("no value was read", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UntilAsync_RestartOnChange_ValueThatChangesOnceThenStalls_TimesOut()
    {
        // On a fake clock: on the real one, a slow machine used up the timeout before the third read (MFC-1219).
        var clock = new ManualClock();
        var calls = 0;

        var wait = TestWait.UntilAsync(
            _ => Task.FromResult(Math.Min(Interlocked.Increment(ref calls), 3)),
            value => value < 0,
            value => $"stalled at {value}",
            Short,
            restartOnChange: true,
            clock);
        await AdvanceUntilDoneAsync(clock, wait);
        var error = await Assert.ThrowsAsync<TimeoutException>(() => wait);

        Assert.Contains("stalled at 3", error.Message, StringComparison.Ordinal);

        // The value last changed on the third read, two poll steps of 1 ms after the start.
        Assert.Equal(TestWait.Scale(Short) + TimeSpan.FromMilliseconds(2), clock.GetElapsedTime(0));
    }

    [Fact]
    public async Task UntilAsync_NonPositiveTimeout_IsRejected()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => TestWait.UntilAsync(() => true, () => "x", Timeout.InfiniteTimeSpan));
    }

    /// <summary>
    /// Advances the clock 1 ms at a time, each time only once the wait is between two reads: its timeout and its poll step
    /// are both armed then, so no time passes while it reads.
    /// </summary>
    private static async Task AdvanceUntilDoneAsync(ManualClock clock, Task wait)
    {
        while (!wait.IsCompleted)
        {
            await TestWait.UntilAsync(() => wait.IsCompleted || clock.ActiveTimerCount == 2, () => $"the next poll step; {clock.ActiveTimerCount} timers");
            if (!wait.IsCompleted)
            {
                clock.Advance(1);
            }
        }
    }
}
