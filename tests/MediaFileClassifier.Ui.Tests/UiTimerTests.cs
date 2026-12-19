using System.Reflection;
using Avalonia.Threading;
using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Ui.Tests;

/// <summary>
/// Tests for <see cref="UiTimer"/>, the view models' timer on an injected clock (MFC-1131).
/// </summary>
public sealed class UiTimerTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

    [Fact]
    public Task Tick_FollowsTheClock_AndRepeatsUntilStopped() => TestApp.RunAsync(() =>
    {
        var clock = new ManualClock();
        using var timer = new UiTimer(clock, Interval);
        var ticks = 0;
        timer.Tick += (_, _) => ticks++;

        timer.Start();
        clock.Advance(Interval - TimeSpan.FromMilliseconds(1));
        Assert.Equal(0, ticks);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, ticks);
        clock.Advance(Interval);
        Assert.Equal(2, ticks);

        timer.Stop();
        clock.Advance(Interval * 3);

        Assert.Equal(2, ticks);
        Assert.False(timer.IsEnabled);
    });

    [Fact]
    public Task Start_WhileRunning_DoesNotMoveTheTick_AndStopThenStartRestartsThePause() => TestApp.RunAsync(() =>
    {
        var clock = new ManualClock();
        using var timer = new UiTimer(clock, Interval);
        var ticks = 0;
        timer.Tick += (_, _) => ticks++;

        timer.Start();
        clock.Advance(Interval / 2);
        timer.Start();
        clock.Advance(Interval / 2);
        Assert.Equal(1, ticks);

        timer.Stop();
        timer.Start();
        clock.Advance(Interval - TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, ticks);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(2, ticks);
    });

    [Fact]
    public Task Tick_StoppedInItsHandler_DoesNotRepeat() => TestApp.RunAsync(() =>
    {
        var clock = new ManualClock();
        using var timer = new UiTimer(clock, Interval);
        var ticks = 0;
        timer.Tick += (_, _) =>
        {
            ticks++;
            timer.Stop();
        };

        timer.Start();
        clock.Advance(Interval * 5);

        Assert.Equal(1, ticks);
        Assert.Equal(0, clock.ActiveTimerCount);
    });

    [Fact]
    public Task Tick_WhoseHandlerThrows_DoesNotEndTheTimer() => TestApp.RunAsync(() =>
    {
        var clock = new ManualClock();
        using var timer = new UiTimer(clock, Interval);
        var ticks = 0;
        timer.Tick += (_, _) =>
        {
            ticks++;
            throw new InvalidOperationException("handler failed");
        };
        timer.Start();

        Assert.Throws<InvalidOperationException>(() => clock.Advance(Interval));
        Assert.Throws<InvalidOperationException>(() => clock.Advance(Interval));

        Assert.Equal(2, ticks);
        Assert.True(timer.IsEnabled);
    });

    [Fact]
    public Task Dispose_DropsAPendingTick_AndLaterStartsDoNothing() => TestApp.RunAsync(() =>
    {
        var clock = new ManualClock();
        var timer = new UiTimer(clock, Interval);
        var ticks = 0;
        timer.Tick += (_, _) => ticks++;
        timer.Start();

        timer.Dispose();
        timer.Start();
        clock.Advance(Interval * 3);

        Assert.Equal(0, ticks);
        Assert.False(timer.IsEnabled);
        Assert.Equal(0, clock.ActiveTimerCount);
    });

    [Fact]
    public Task Tick_FiredOnAnotherThread_ReachesTheUiThread_UnlessStoppedBeforeItRuns() => TestApp.RunAsync(() =>
    {
        var clock = new ManualClock();
        using var timer = new UiTimer(clock, Interval);
        var tickThreads = new List<int>();
        timer.Tick += (_, _) => tickThreads.Add(Environment.CurrentManagedThreadId);
        timer.Start();

        // The clock fires on a thread pool thread, as the system clock does: the tick is posted to this thread.
        AdvanceOnAnotherThread(clock);
        Assert.Empty(tickThreads);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([Environment.CurrentManagedThreadId], tickThreads);

        // A tick that was posted when the timer is stopped never runs.
        AdvanceOnAnotherThread(clock);
        timer.Stop();
        Dispatcher.UIThread.RunJobs();
        Assert.Single(tickThreads);
    });

    [Fact]
    public Task Tick_OnAnotherThread_AfterTheUiDispatcherWasReset_GoesToTheTimersDispatcher_AndMakesNoNewOne() => TestApp.RunAsync(() =>
    {
        // The headless session clears Dispatcher.UIThread before each test. A tick of an earlier test's timer that read
        // the static then made a dispatcher owned by the clock's thread, and the next test's setup threw (MFC-1142).
        var uiThreadField = typeof(Dispatcher).GetField("s_uiThread", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(uiThreadField);
        var clock = new ManualClock();
        using var timer = new UiTimer(clock, Interval);
        var ticks = 0;
        timer.Tick += (_, _) => ticks++;
        timer.Start();
        var own = Dispatcher.UIThread;

        uiThreadField.SetValue(null, null);
        try
        {
            AdvanceOnAnotherThread(clock);
            Assert.Null(uiThreadField.GetValue(null));
        }
        finally
        {
            uiThreadField.SetValue(null, own);
        }

        own.RunJobs();
        Assert.Equal(1, ticks);
    });

    [Fact]
    public void Tick_AfterTheDispatcherWasTornDown_IsDroppedWithoutAnException_AndStopsTheTimer()
    {
        // As at the end of a headless test (MFC-1154): the clock fires off the UI thread and Post throws.
        var clock = new ManualClock();
        var uiThread = new FakeUiThread { PostFailure = new NullReferenceException() };
        using var timer = new UiTimer(clock, Interval, uiThread);
        var ticks = 0;
        timer.Tick += (_, _) => ticks++;
        timer.Start();

        clock.Advance(Interval);
        clock.Advance(Interval * 3);

        Assert.Equal(0, ticks);
        Assert.Equal(1, uiThread.Posts);
        Assert.False(timer.IsEnabled);
        Assert.Equal(0, clock.ActiveTimerCount);
    }

    [Fact]
    public void Tick_WhenTheDispatcherCantBeReached_IsDroppedWithoutAnException()
    {
        var clock = new ManualClock();
        var uiThread = new FakeUiThread { AccessFailure = new InvalidOperationException("no dispatcher") };
        using var timer = new UiTimer(clock, Interval, uiThread);
        var ticks = 0;
        timer.Tick += (_, _) => ticks++;
        timer.Start();

        clock.Advance(Interval);

        Assert.Equal(0, ticks);
        Assert.False(timer.IsEnabled);
        Assert.Equal(0, clock.ActiveTimerCount);
    }

    [Fact]
    public void RunningOnSystemClock_ListsAStartedTimer_UntilItIsStoppedOrDisposed()
    {
#pragma warning disable RS0030 // the list the UI tests' leak check reads holds only system-clock timers, MFC-1176
        using var timer = new UiTimer(TimeProvider.System, TimeSpan.FromHours(1), new FakeUiThread());
#pragma warning restore RS0030
        timer.Tick += (_, _) => { };
        Assert.DoesNotContain(timer, UiTimer.RunningOnSystemClock);

        timer.Start();
        Assert.Contains(timer, UiTimer.RunningOnSystemClock);
        Assert.Contains(nameof(UiTimerTests), timer.Describe(), StringComparison.Ordinal);
        timer.Stop();
        Assert.DoesNotContain(timer, UiTimer.RunningOnSystemClock);

        timer.Start();
        timer.Dispose();
        Assert.DoesNotContain(timer, UiTimer.RunningOnSystemClock);
    }

    [Fact]
    public void RunningOnSystemClock_LeavesOutATimerOnAnotherClock()
    {
        using var timer = new UiTimer(new ManualClock(), Interval, new FakeUiThread());

        timer.Start();

        Assert.DoesNotContain(timer, UiTimer.RunningOnSystemClock);
    }

    // Waits by spinning: a blocking wait on the UI thread would let the dispatcher run the posted tick.
    private static void AdvanceOnAnotherThread(ManualClock clock)
    {
        var advancing = Task.Run(() => clock.Advance(Interval), TestContext.Current.CancellationToken);
        SpinWait.SpinUntil(() => advancing.IsCompleted);
        advancing.GetAwaiter().GetResult();
    }

    private sealed class FakeUiThread : IUiTimerThread
    {
        public Exception? AccessFailure { get; init; }

        public Exception? PostFailure { get; init; }

        public int Posts { get; private set; }

        public bool CheckAccess() => AccessFailure is null ? false : throw AccessFailure;

        public void Post(Action action)
        {
            Posts++;
            if (PostFailure is not null)
            {
                throw PostFailure;
            }
        }
    }
}
