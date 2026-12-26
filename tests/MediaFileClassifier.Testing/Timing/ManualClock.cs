namespace MediaFileClassifier.Testing.Timing;

/// <summary>
/// The one fake clock of the tests (MFC-1127, D740): its time moves, and its one-shot and periodic timers fire, only when
/// the test advances it. Pass it wherever the code takes a <see cref="TimeProvider"/>, including
/// <c>Task.Delay(delay, timeProvider, token)</c>, which arms one of its timers.
/// </summary>
/// <remarks>
/// <para>
/// Timers fire on the thread that calls <see cref="Advance(TimeSpan)"/>, in due order, outside the clock's lock, so a
/// callback may read the clock and create or change timers. Timers may be created, changed and disposed from other
/// threads while it advances. A period of zero or less is one-shot, like <see cref="System.Threading.Timer"/>'s.
/// Advance from one thread at a time (the test's).
/// </para>
/// <para>
/// There is no auto-advance. When the code arms its timer on another thread, wait until it has
/// (<c>await TestWait.UntilAsync(() =&gt; clock.ActiveTimerCount &gt; 0, …)</c>) before advancing, or the advance
/// happens first and the timer falls due only after the next one.
/// </para>
/// <para>
/// <see cref="TimeProvider.GetTimestamp"/> and <see cref="TimeProvider.GetElapsedTime(long)"/> follow the fake time too.
/// </para>
/// </remarks>
public sealed class ManualClock : TimeProvider
{
    private readonly List<ManualTimer> timers = [];
    private readonly Lock syncRoot = new();
    private DateTimeOffset start;
    private TimeZoneInfo? localTimeZone;
    private TimeSpan now;

    /// <summary>
    /// Initializes a new instance of the <see cref="ManualClock"/> class.
    /// </summary>
    /// <param name="start">The time it starts at; the Unix epoch by default.</param>
    /// <param name="localTimeZone">The zone <see cref="TimeProvider.GetLocalNow"/> uses; this machine's zone by default.</param>
    public ManualClock(DateTimeOffset? start = null, TimeZoneInfo? localTimeZone = null)
    {
        this.start = start ?? DateTimeOffset.UnixEpoch;
        this.localTimeZone = localTimeZone;
    }

    /// <inheritdoc />
    public override TimeZoneInfo LocalTimeZone => localTimeZone ?? base.LocalTimeZone;

    /// <inheritdoc />
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>
    /// Gets how many timers are armed (due to fire on some advance): a test waits on it before it advances past a delay
    /// the code arms on another thread.
    /// </summary>
    public int ActiveTimerCount
    {
        get
        {
            lock (syncRoot)
            {
                return timers.Count(timer => timer.DueAt is not null);
            }
        }
    }

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow()
    {
        lock (syncRoot)
        {
            return start + now;
        }
    }

    /// <inheritdoc />
    public override long GetTimestamp()
    {
        lock (syncRoot)
        {
            return now.Ticks;
        }
    }

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new ManualTimer(this, callback, state);
        lock (syncRoot)
        {
            timers.Add(timer);
            timer.Arm(dueTime, period);
        }

        return timer;
    }

    /// <summary>
    /// Sets the clock on the wall forward or back, as a user or a time server does. No timer fires, and
    /// <see cref="TimeProvider.GetTimestamp"/> doesn't change.
    /// </summary>
    /// <param name="change">How far; negative to set it back.</param>
    public void ShiftWallClock(TimeSpan change)
    {
        lock (syncRoot)
        {
            start += change;
        }
    }

    /// <summary>
    /// Changes the local time zone.
    /// </summary>
    /// <param name="zone">The new zone.</param>
    public void SetLocalTimeZone(TimeZoneInfo zone) => localTimeZone = zone;

    /// <summary>
    /// Moves the time on, firing every timer that comes due on the way.
    /// </summary>
    /// <param name="time">How far; zero fires the timers already due.</param>
    public void Advance(TimeSpan time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(time, TimeSpan.Zero);
        TimeSpan end;
        lock (syncRoot)
        {
            end = now + time;
        }

        while (true)
        {
            ManualTimer? next;
            lock (syncRoot)
            {
                next = timers.Where(timer => timer.DueAt <= end).MinBy(timer => timer.DueAt);
                if (next is null)
                {
                    now = end;
                    return;
                }

                now = next.DueAt!.Value;
                next.Rearm();
            }

            next.Fire();
        }
    }

    /// <summary>
    /// Moves the time on by <paramref name="milliseconds"/>, firing every timer that comes due on the way.
    /// </summary>
    /// <param name="milliseconds">How far, in milliseconds.</param>
    public void Advance(int milliseconds) => Advance(TimeSpan.FromMilliseconds(milliseconds));

    /// <summary>
    /// Moves the time one second on, so that each step of a test gets its own, later timestamp.
    /// </summary>
    /// <returns>The new time.</returns>
    public DateTimeOffset Tick()
    {
        Advance(TimeSpan.FromSeconds(1));
        return GetUtcNow();
    }

    private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan period = Timeout.InfiniteTimeSpan;
        private bool disposed;

        public TimeSpan? DueAt { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock.syncRoot)
            {
                if (disposed)
                {
                    return false;
                }

                Arm(dueTime, period);
            }

            return true;
        }

        // Called under the clock's lock.
        public void Arm(TimeSpan dueTime, TimeSpan period)
        {
            this.period = period;
            DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : clock.now + (dueTime < TimeSpan.Zero ? TimeSpan.Zero : dueTime);
        }

        // Called under the clock's lock: sets the next due time before the callback runs.
        public void Rearm() => DueAt = period == Timeout.InfiniteTimeSpan || period <= TimeSpan.Zero ? null : clock.now + period;

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (clock.syncRoot)
            {
                disposed = true;
                DueAt = null;
                clock.timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
