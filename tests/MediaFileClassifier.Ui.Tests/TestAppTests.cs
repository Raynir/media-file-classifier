using System.Reflection;
using Xunit.Sdk;
using Xunit.v3;

namespace MediaFileClassifier.Ui.Tests;

/// <summary>
/// Guards the test harness settings that keep the headless UI tests stable (MFC-984).
/// </summary>
public sealed class TestAppTests
{
    [Fact]
    public void Assembly_RunsTestsOneAtATime()
    {
        var parallelization = typeof(TestApp).Assembly.GetCustomAttribute<ParallelizationAttribute>();

        Assert.NotNull(parallelization);
        Assert.Equal(ParallelMode.None, parallelization.GetMode());
    }

    [Fact]
    public async Task RunAsync_AsyncBody_FailsWhenBodyThrowsAfterAwait()
    {
        // MFC-1141: the helper used to complete at the body's first await, so a later failure never reached the test.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestApp.RunAsync(async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("after await");
        }));

        Assert.Equal("after await", error.Message);
    }

    [Fact]
    public async Task RunAsync_AsyncBody_RunsToTheEndOnTheUiThread()
    {
        var reachedEnd = false;
        var onUiThreadAfterAwait = false;

        await TestApp.RunAsync(async () =>
        {
            await Task.Yield();
            onUiThreadAfterAwait = Avalonia.Threading.Dispatcher.UIThread.CheckAccess();
            await Task.Run(() => { }, TestContext.Current.CancellationToken);
            reachedEnd = true;
        });

        Assert.True(onUiThreadAfterAwait);
        Assert.True(reachedEnd);
    }

    [Fact]
    public async Task RunAsync_WrongThreadError_AddsTheWorkQueuedOnTheUiDispatcher()
    {
        const string WrongThread = "The calling thread cannot access this object because a different thread owns it.";

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestApp.RunAsync(() => throw new InvalidOperationException(WrongThread)));

        Assert.StartsWith(WrongThread + " Work queued on the UI dispatcher (MFC-1142):", error.Message, StringComparison.Ordinal);
        Assert.Contains("thread", error.Message, StringComparison.Ordinal);
        Assert.Equal(WrongThread, error.InnerException?.Message);
    }

    [Fact]
    public Task StrayDispatcherReport_OnTheUiDispatcher_NamesThePostedWork_AndTheOwningThread() => TestApp.RunAsync(() =>
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(QueuedWork);

        var lines = StrayDispatcherReport.Describe(Avalonia.Threading.Dispatcher.UIThread);

        Assert.Contains(lines, line => line.Contains($"{typeof(TestAppTests).FullName}.{nameof(QueuedWork)}", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains($": thread {Environment.CurrentManagedThreadId} ", StringComparison.Ordinal));
    });

    [Fact]
    public async Task RunAsync_OtherErrors_AreNotChanged()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestApp.RunAsync(() => throw new InvalidOperationException("other")));

        Assert.Equal("other", error.Message);
    }

    [Fact]
    public void StrayDispatcherReport_ListsDelegatesWithWhatTheirClosuresHold_AndThreads()
    {
        var owner = new TestAppTests();
        var graph = new Holder([(Action)(() => owner.GetHashCode()), null], Thread.CurrentThread);

        var lines = StrayDispatcherReport.Describe(graph);

        Assert.Contains(lines, line => line.StartsWith("dispatcher.Work[0]: ", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains($"holds owner: {typeof(TestAppTests).FullName}", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith($"dispatcher.Owner: thread {Environment.CurrentManagedThreadId} ", StringComparison.Ordinal));
    }

    private static void QueuedWork()
    {
    }

    private sealed record Holder(object?[] Work, Thread Owner);
}
