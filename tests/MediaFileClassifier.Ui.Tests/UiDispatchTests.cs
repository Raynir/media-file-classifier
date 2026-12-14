using Avalonia.Threading;

namespace MediaFileClassifier.Ui.Tests;

/// <summary>
/// Tests for <see cref="UiDispatch"/>, the posts of handlers of events raised off the UI thread (MFC-1164).
/// </summary>
public sealed class UiDispatchTests
{
    [Fact]
    public Task Post_RunsTheWorkOnTheUiThreadLater() => TestApp.RunAsync(() =>
    {
        var ran = 0;

        Assert.True(UiDispatch.Post(() => ran++));
        Assert.Equal(0, ran);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, ran);
    });

    [Fact]
    public void Post_DispatcherTornDown_DropsTheWorkWithoutThrowing()
    {
        // As at the end of a headless test (MFC-1154): Avalonia's Post throws a NullReferenceException.
        var ran = false;

        var posted = UiDispatch.Post(() => ran = true, DispatcherPriority.Default, (_, _) => throw new NullReferenceException());

        Assert.False(posted);
        Assert.False(ran);
    }

    [Fact]
    public async Task Post_FromAThreadPoolThreadAfterTeardown_DoesNotThrow()
    {
        var posted = await Task.Run(
            () => UiDispatch.Post(() => { }, DispatcherPriority.Background, (_, _) => throw new InvalidOperationException("no dispatcher")),
            TestContext.Current.CancellationToken);

        Assert.False(posted);
    }
}
