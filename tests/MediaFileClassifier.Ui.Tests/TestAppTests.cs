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
}
