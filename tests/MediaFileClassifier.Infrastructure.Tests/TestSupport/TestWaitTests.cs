using System.Diagnostics;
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
        var timeout = TimeSpan.FromMilliseconds(500);
        var running = Stopwatch.StartNew();
        var reads = 0;
        await TestWait.UntilAsync(
            _ => Task.FromResult(++reads),
            _ => running.Elapsed > TestWait.Scale(timeout) * 1.5,
            read => $"time to pass; {read} reads",
            timeout,
            restartOnChange: true);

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
                await Task.Delay(Timeout.Infinite, token);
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
        var calls = 0;

        var error = await Assert.ThrowsAsync<TimeoutException>(() => TestWait.UntilAsync(
            _ => Task.FromResult(Math.Min(Interlocked.Increment(ref calls), 3)),
            value => value < 0,
            value => $"stalled at {value}",
            Short,
            restartOnChange: true));

        Assert.Contains("stalled at 3", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UntilAsync_NonPositiveTimeout_IsRejected()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => TestWait.UntilAsync(() => true, () => "x", Timeout.InfiniteTimeSpan));
    }
}
