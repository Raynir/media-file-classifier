using System.Collections.Concurrent;
using Avalonia.Threading;

namespace MediaFileClassifier.Ui;

/// <summary>
/// A timer for the UI thread that runs on an injected <see cref="TimeProvider"/> (MFC-1131): the debounces and refresh
/// intervals of the view models use it in place of <see cref="DispatcherTimer"/>, so tests move them with a fake clock.
/// <see cref="Tick"/> is raised on the UI thread: at once when the clock fires it there (a fake clock advanced by a
/// test), otherwise through the dispatcher at background priority, as <see cref="DispatcherTimer"/> does. Like it,
/// the timer ticks again one <see cref="Interval"/> after a tick ends until it is stopped. A tick that was due or
/// already posted when <see cref="Stop"/> or <see cref="Dispose"/> ran never reaches <see cref="Tick"/>, and neither
/// does one from before a restart: every start arms a new clock timer that only knows its own generation. A handler
/// that throws doesn't end the timer. A tick that arrives after the UI dispatcher was torn down (the end of a headless
/// test) is dropped and stops the timer, so it never throws on a thread pool thread, where it would end the process
/// (MFC-1154). It keeps the dispatcher that <see cref="Dispatcher.UIThread"/> gives when it is made, and never reads
/// the static again (MFC-1142); the app has one dispatcher, so it may be made on any thread. The timers that run on
/// <see cref="TimeProvider.System"/> are listed in <see cref="RunningOnSystemClock"/>, so the UI tests can fail a test
/// that leaves one running into the next test (MFC-1176); that list changes nothing for the app.
/// </summary>
public sealed class UiTimer : IDisposable
{
    // The running timers on the system clock, for the UI tests' leak check (MFC-1176). A running timer is kept alive by
    // its clock timer anyway, so the list holds nothing longer than the clock does.
    private static readonly ConcurrentDictionary<UiTimer, byte> SystemClockTimers = new();

    private readonly object gate = new();
    private readonly TimeProvider clock;
    private readonly IUiTimerThread uiThread;
    private ITimer? timer;
    private int generation;
    private bool isEnabled;
    private bool isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="UiTimer"/> class.
    /// </summary>
    /// <param name="clock">Times the interval.</param>
    /// <param name="interval">The time between starting (or the last tick) and a tick.</param>
    public UiTimer(TimeProvider clock, TimeSpan interval)
        : this(clock, interval, new AvaloniaUiThread(Dispatcher.UIThread))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="UiTimer"/> class on the given UI thread: for tests that replace
    /// the dispatcher.
    /// </summary>
    /// <param name="clock">Times the interval.</param>
    /// <param name="interval">The time between starting (or the last tick) and a tick.</param>
    /// <param name="uiThread">The UI thread the ticks are raised on.</param>
    internal UiTimer(TimeProvider clock, TimeSpan interval, IUiTimerThread uiThread)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(uiThread);
        this.clock = clock;
        this.uiThread = uiThread;
        Interval = interval;
    }

    /// <summary>
    /// Raised on the UI thread when the interval has passed.
    /// </summary>
    public event EventHandler? Tick;

    /// <summary>
    /// Gets or sets the time to the next tick. A change applies from the next start.
    /// </summary>
    public TimeSpan Interval { get; set; }

    /// <summary>
    /// Gets a value indicating whether the timer is running, that is started and not yet stopped.
    /// </summary>
    public bool IsEnabled
    {
        get
        {
            lock (gate)
            {
                return isEnabled;
            }
        }
    }

    /// <summary>
    /// Gets the timers on <see cref="TimeProvider.System"/> that are started and not yet stopped or disposed: the UI
    /// tests check it after each test (MFC-1176).
    /// </summary>
    internal static IReadOnlyCollection<UiTimer> RunningOnSystemClock => [.. SystemClockTimers.Keys];

    /// <summary>
    /// Describes the timer for a test failure: its interval and the handlers of <see cref="Tick"/>.
    /// </summary>
    /// <returns>The description.</returns>
    internal string Describe()
    {
        var handlers = Tick?.GetInvocationList()
            .Select(handler => $"{handler.Method.DeclaringType?.FullName}.{handler.Method.Name}")
            .ToArray() ?? [];
        return $"UiTimer every {Interval} ticking {(handlers.Length == 0 ? "no handler" : string.Join(", ", handlers))}";
    }

    /// <summary>
    /// Starts the timer. Does nothing when it already runs.
    /// </summary>
    public void Start()
    {
        lock (gate)
        {
            if (isEnabled || isDisposed)
            {
                return;
            }

            SetEnabled(true);
            generation++;
            Arm();
        }
    }

    /// <summary>
    /// Stops the timer; a tick that has not run yet is dropped.
    /// </summary>
    public void Stop()
    {
        ITimer? old;
        lock (gate)
        {
            SetEnabled(false);
            generation++;
            (old, timer) = (timer, null);
        }

        old?.Dispose();
    }

    /// <summary>
    /// Stops the timer and releases it; no tick follows.
    /// </summary>
    public void Dispose()
    {
        ITimer? old;
        lock (gate)
        {
            isDisposed = true;
            SetEnabled(false);
            generation++;
            (old, timer) = (timer, null);
        }

        old?.Dispose();
    }

    // Called under the gate.
    private void SetEnabled(bool enabled)
    {
        isEnabled = enabled;
        if (!ReferenceEquals(clock, TimeProvider.System))
        {
            return;
        }

        if (enabled)
        {
            SystemClockTimers.TryAdd(this, 0);
        }
        else
        {
            SystemClockTimers.TryRemove(this, out _);
        }
    }

    // Called under the gate. The timer is new for each arming, so a callback already on its way from an earlier one
    // carries an older generation and is dropped.
    private void Arm()
    {
        var due = generation;
        var old = timer;
        timer = clock.CreateTimer(_ => OnElapsed(due), null, Interval, Timeout.InfiniteTimeSpan);
        old?.Dispose();
    }

    private void OnElapsed(int due)
    {
        lock (gate)
        {
            if (!isEnabled || generation != due)
            {
                return;
            }
        }

        // Outside the try, so a handler's exception still reaches the clock's caller, as it does on the UI thread.
        if (TryPost(due))
        {
            return;
        }

        Raise(due);
    }

    // Posts the tick when the clock fired off the UI thread; false when it fired on the UI thread, so the caller raises
    // it at once. A dispatcher that was torn down drops the tick and stops this generation: Avalonia's Post throws then
    // (a NullReferenceException after a headless test's teardown), and on a thread pool thread that would end the
    // process. After a normal shutdown, Post only queues a job that never runs.
    private bool TryPost(int due)
    {
        try
        {
            if (uiThread.CheckAccess())
            {
                return false;
            }

            uiThread.Post(() => Raise(due));
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The dispatcher is gone; the UI that would show the tick is too.
        }

        StopGeneration(due);
        return true;
    }

    private void StopGeneration(int due)
    {
        ITimer? old;
        lock (gate)
        {
            if (generation != due)
            {
                return;
            }

            SetEnabled(false);
            generation++;
            (old, timer) = (timer, null);
        }

        old?.Dispose();
    }

    private void Raise(int due)
    {
        lock (gate)
        {
            if (!isEnabled || generation != due)
            {
                return;
            }
        }

        try
        {
            Tick?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            lock (gate)
            {
                // Not stopped (or restarted) by the handler: tick again one interval after this one ended, also when
                // the handler threw, as a DispatcherTimer does.
                if (isEnabled && generation == due)
                {
                    Arm();
                }
            }
        }
    }

    // The dispatcher Dispatcher.UIThread gave when the timer was made, not one read when the clock fires: on a pool thread
    // that read makes a new dispatcher owned by that thread whenever the static was reset, as a headless test session
    // does before each test, and the next test's setup then fails with "a different thread owns it" (MFC-1142). The app
    // has one dispatcher for its whole life, so there it is the same object.
    private sealed class AvaloniaUiThread(Dispatcher dispatcher) : IUiTimerThread
    {
        public bool CheckAccess() => dispatcher.CheckAccess();

        public void Post(Action action) => dispatcher.Post(action, DispatcherPriority.Background);
    }
}
