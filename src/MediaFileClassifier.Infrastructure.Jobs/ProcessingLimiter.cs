using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.Jobs;

/// <summary>
/// Chooses the processing level from the settings, the power source and whether the computer is in use (E05-S06). The
/// strictest level wins.
/// </summary>
/// <remarks>
/// Slowing down is immediate. To avoid flapping, speeding up waits: for <see cref="MainsDelay"/> of steady mains power
/// (D1028), and for the chosen time without input or a full-screen app (D1023). A locked session is idle at once
/// (D1027). A power source or activity the platform can't tell never slows processing down.
/// </remarks>
/// <param name="power">The power source.</param>
/// <param name="activity">The user's activity.</param>
/// <param name="fullScreen">Tells whether an app is in full screen.</param>
/// <param name="settingsStore">The settings, resolved when watching starts.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
internal sealed partial class ProcessingLimiter(
    IPowerStatus power,
    IUserActivityMonitor activity,
    IFullScreenMonitor fullScreen,
    Func<ISettingsStore> settingsStore,
    TimeProvider clock,
    ILogger<ProcessingLimiter> logger) : IProcessingLimiter, IDisposable
{
    /// <summary>
    /// How long mains power must last before processing speeds up again, so a loose plug doesn't start and stop work.
    /// </summary>
    internal static readonly TimeSpan MainsDelay = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How often the computer is checked for input and full-screen apps, which raise no event.
    /// </summary>
    internal static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(2);

    private readonly Lock gate = new();
    private ISettingsStore? settings;
    private ITimer? timer;
    private bool onBattery;
    private bool inUse;
    private bool ignored;
    private volatile ProcessingLimitState current = ProcessingLimitState.FullSpeed;

    // When mains power came back while processing is still limited for the battery.
    private long? mainsSince;

    // When an app was last seen in full screen.
    private long? lastFullScreen;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public event EventHandler? Resumed;

    /// <inheritdoc />
    public ProcessingLimitState Current => current;

    /// <inheritdoc />
    public void IgnoreLimits() => SetIgnored(true);

    /// <inheritdoc />
    public void UseLimitsAgain() => SetIgnored(false);

    /// <inheritdoc />
    public void Start()
    {
        lock (gate)
        {
            if (settings is not null)
            {
                return;
            }

            settings = settingsStore();
            timer = clock.CreateTimer(_ => Update(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            settings.Changed += OnSettingChanged;
            power.Changed += OnConditionsChanged;
            power.Resumed += OnResumed;
            activity.Changed += OnConditionsChanged;
        }

        Update();
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (gate)
        {
            if (settings is null)
            {
                return;
            }

            settings.Changed -= OnSettingChanged;
            power.Changed -= OnConditionsChanged;
            power.Resumed -= OnResumed;
            activity.Changed -= OnConditionsChanged;
            timer?.Dispose();
            timer = null;
            settings = null;
            onBattery = false;
            inUse = false;
            ignored = false;
            mainsSince = null;
            lastFullScreen = null;
            if (current == ProcessingLimitState.FullSpeed)
            {
                return;
            }

            current = ProcessingLimitState.FullSpeed;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    private void OnSettingChanged(object? sender, SettingChangedEventArgs e)
    {
        if (e.Setting == ThrottlingSettings.OnBattery
            || e.Setting == ThrottlingSettings.WhileInUse
            || e.Setting == ThrottlingSettings.InputCounts
            || e.Setting == ThrottlingSettings.FullScreenCounts
            || e.Setting == ThrottlingSettings.FullSpeedAfter)
        {
            Update();
        }
    }

    private void OnConditionsChanged(object? sender, EventArgs e) => Update();

    private void OnResumed(object? sender, EventArgs e) => Resumed?.Invoke(this, EventArgs.Empty);

    private void SetIgnored(bool value)
    {
        lock (gate)
        {
            if (settings is null || ignored == value)
            {
                return;
            }

            ignored = value;
        }

        Update();
    }

    /// <summary>
    /// Reads the conditions again, and sets the timer for the next moment they can change without an event.
    /// </summary>
    private void Update()
    {
        ProcessingLimitState state;
        lock (gate)
        {
            // An event or a timer that raced Stop.
            if (settings is null || timer is null)
            {
                return;
            }

            var next = Earliest(UpdateBattery(settings), UpdateInUse(settings));
            timer.Change(next ?? Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            state = GetState(settings);
            if (state == current)
            {
                return;
            }

            current = state;
        }

        LogState(state.Level, state.Reason, state.IsIgnored);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // The strictest level; between equal ones, the reasons in the order of ProcessingLimitReason. The schedule of
    // MFC-618 comes first here, with the time it ends.
    private ProcessingLimitState GetState(ISettingsStore store)
    {
        if (ignored)
        {
            return ProcessingLimitState.FullSpeed with { IsIgnored = true };
        }

        var state = ProcessingLimitState.FullSpeed;
        Limit(onBattery, ThrottlingSettings.OnBattery, ProcessingLimitReason.Battery);
        Limit(inUse, ThrottlingSettings.WhileInUse, ProcessingLimitReason.InUse);
        return state;

        void Limit(bool applies, ChoiceSetting<ProcessingLevel> setting, ProcessingLimitReason reason)
        {
            if (applies && store.Get(setting) is var level && level > state.Level)
            {
                state = new ProcessingLimitState(level, reason);
            }
        }
    }

    // Returns when to check again, or null when an event tells.
    private TimeSpan? UpdateBattery(ISettingsStore store)
    {
        var limits = power.IsAvailable && store.Get(ThrottlingSettings.OnBattery) != ProcessingLevel.FullSpeed;
        if (limits && power.Source == PowerSource.Battery)
        {
            onBattery = true;
            mainsSince = null;
            return null;
        }

        if (limits && onBattery)
        {
            mainsSince ??= clock.GetTimestamp();
            var left = MainsDelay - clock.GetElapsedTime(mainsSince.Value);
            if (left > TimeSpan.Zero)
            {
                return AtLeastAMillisecond(left);
            }
        }

        onBattery = false;
        mainsSince = null;
        return null;
    }

    // Returns when to check again, or null when an event tells.
    private TimeSpan? UpdateInUse(ISettingsStore store)
    {
        // Both off isn't a valid choice, so it means both.
        var inputTicked = store.Get(ThrottlingSettings.InputCounts);
        var fullScreenTicked = store.Get(ThrottlingSettings.FullScreenCounts);
        var inputCounts = activity.IsAvailable && (inputTicked || !fullScreenTicked);
        var fullScreenCounts = fullScreen.IsAvailable && (fullScreenTicked || !inputTicked);
        if (store.Get(ThrottlingSettings.WhileInUse) == ProcessingLevel.FullSpeed || (!inputCounts && !fullScreenCounts))
        {
            inUse = false;
            lastFullScreen = null;
            return null;
        }

        var user = activity.IsAvailable ? activity.Read() : default;
        if (user.IsLocked)
        {
            // Unlocking raises an event.
            inUse = false;
            lastFullScreen = null;
            return null;
        }

        var delay = TimeSpan.FromMinutes((int)store.Get(ThrottlingSettings.FullSpeedAfter));
        var left = inputCounts ? delay - user.SinceLastInput : TimeSpan.Zero;
        if (!fullScreenCounts)
        {
            lastFullScreen = null;
        }
        else if (fullScreen.IsAnyAppFullScreen())
        {
            lastFullScreen = clock.GetTimestamp();
        }

        if (lastFullScreen is { } seen && delay - clock.GetElapsedTime(seen) is var fullScreenLeft && fullScreenLeft > left)
        {
            left = fullScreenLeft;
        }

        inUse = left > TimeSpan.Zero;

        // While full screen counts, it's looked at all the time, so the delay starts when the app leaves it.
        return !inUse || (fullScreenCounts && left > CheckInterval) ? CheckInterval : AtLeastAMillisecond(left);
    }

    // Timers count whole milliseconds, so a shorter rest would fire at once, again and again.
    private static TimeSpan AtLeastAMillisecond(TimeSpan time) => TimeSpan.FromMilliseconds(Math.Ceiling(time.TotalMilliseconds));

    private static TimeSpan? Earliest(TimeSpan? first, TimeSpan? second) =>
        first is { } a && second is { } b ? (a < b ? a : b) : first ?? second;

    [LoggerMessage(LogLevel.Information, "Processing level: {Level}, reason {Reason}, limits ignored {Ignored}")]
    private partial void LogState(ProcessingLevel level, ProcessingLimitReason reason, bool ignored);
}
