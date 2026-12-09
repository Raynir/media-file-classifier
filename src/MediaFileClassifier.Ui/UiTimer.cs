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
/// that throws doesn't end the timer. Create it on the UI thread.
/// </summary>
public sealed class UiTimer : IDisposable
{
    private readonly object gate = new();
    private readonly TimeProvider clock;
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
    {
        ArgumentNullException.ThrowIfNull(clock);
        this.clock = clock;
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

            isEnabled = true;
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
            isEnabled = false;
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
            isEnabled = false;
            generation++;
            (old, timer) = (timer, null);
        }

        old?.Dispose();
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

        if (Dispatcher.UIThread.CheckAccess())
        {
            Raise(due);
        }
        else
        {
            Dispatcher.UIThread.Post(() => Raise(due), DispatcherPriority.Background);
        }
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
}
