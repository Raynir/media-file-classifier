using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.Jobs;

/// <summary>
/// Slows processing down on battery and while the user uses the computer (E05-S06-T02), when the settings say so.
/// </summary>
/// <remarks>
/// Slowing down is immediate. To avoid flapping, speeding up waits: for <see cref="MainsDelay"/> of steady mains power,
/// and for the idle time without input. A locked session is idle at once. A power source or activity the platform
/// can't tell never slows processing down.
/// </remarks>
/// <param name="power">The power source.</param>
/// <param name="activity">The user's activity.</param>
/// <param name="settingsStore">The settings, resolved when watching starts.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
internal sealed partial class ThrottlingRule(
    IPowerStatus power,
    IUserActivityMonitor activity,
    Func<ISettingsStore> settingsStore,
    TimeProvider clock,
    ILogger<ThrottlingRule> logger) : IPoolLimitRule, IProcessingSpeedOverride, IDisposable
{
    /// <summary>
    /// How long mains power must last before processing speeds up again, so a loose plug doesn't start and stop work.
    /// </summary>
    internal static readonly TimeSpan MainsDelay = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How often an idle computer is checked for input, which raises no event.
    /// </summary>
    internal static readonly TimeSpan InputCheckInterval = TimeSpan.FromSeconds(2);

    private readonly Lock gate = new();
    private ISettingsStore? settings;
    private ITimer? timer;
    private bool onBattery;
    private bool userActive;
    private bool fullSpeed;

    // When mains power came back while processing is still slowed down for the battery.
    private long? mainsSince;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public event EventHandler? FullSpeedChanged;

    /// <inheritdoc />
    public bool IsFullSpeed
    {
        get
        {
            lock (gate)
            {
                return fullSpeed;
            }
        }

        set
        {
            lock (gate)
            {
                if (fullSpeed == value)
                {
                    return;
                }

                fullSpeed = value;
            }

            LogFullSpeed(value);
            FullSpeedChanged?.Invoke(this, EventArgs.Empty);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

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
            activity.Changed -= OnConditionsChanged;
            timer?.Dispose();
            timer = null;
            settings = null;
            onBattery = false;
            userActive = false;
            mainsSince = null;
        }
    }

    /// <inheritdoc />
    public int GetLimit(ResourcePool pool, int configured)
    {
        lock (gate)
        {
            if (fullSpeed)
            {
                return configured;
            }

            var limit = configured;
            if (userActive)
            {
                limit = pool == ResourcePool.Ai ? 1 : Math.Max(1, configured / 2);
            }

            if (onBattery)
            {
                limit = pool == ResourcePool.Ai ? 0 : 1;
            }

            return Math.Min(limit, configured);
        }
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    private void OnSettingChanged(object? sender, SettingChangedEventArgs e)
    {
        if (e.Setting == ThrottlingSettings.SlowDownOnBattery
            || e.Setting == ThrottlingSettings.SlowDownWhileActive
            || e.Setting == ThrottlingSettings.IdleAfterMinutes)
        {
            Update();
        }
    }

    private void OnConditionsChanged(object? sender, EventArgs e) => Update();

    /// <summary>
    /// Reads the conditions again, and sets the timer for the next moment they can change without an event.
    /// </summary>
    private void Update()
    {
        bool battery;
        bool active;
        lock (gate)
        {
            // An event or a timer that raced Stop.
            if (settings is null || timer is null)
            {
                return;
            }

            var before = (onBattery, userActive);
            var next = Earliest(UpdateBattery(settings), UpdateActivity(settings));
            timer.Change(next ?? Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            battery = onBattery;
            active = userActive;
            if (before == (battery, active))
            {
                return;
            }
        }

        LogConditions(battery, active);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Returns when to check again, or null when an event tells.
    private TimeSpan? UpdateBattery(ISettingsStore store)
    {
        var slowDown = power.IsAvailable && store.Get(ThrottlingSettings.SlowDownOnBattery);
        if (slowDown && power.Source == PowerSource.Battery)
        {
            onBattery = true;
            mainsSince = null;
            return null;
        }

        if (slowDown && onBattery)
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
    private TimeSpan? UpdateActivity(ISettingsStore store)
    {
        if (!activity.IsAvailable || !store.Get(ThrottlingSettings.SlowDownWhileActive))
        {
            userActive = false;
            return null;
        }

        var current = activity.Read();
        if (current.IsLocked)
        {
            userActive = false;
            return null;
        }

        var left = TimeSpan.FromMinutes(store.Get(ThrottlingSettings.IdleAfterMinutes)) - current.SinceLastInput;
        userActive = left > TimeSpan.Zero;
        return userActive ? AtLeastAMillisecond(left) : InputCheckInterval;
    }

    // Timers count whole milliseconds, so a shorter rest would fire at once, again and again.
    private static TimeSpan AtLeastAMillisecond(TimeSpan time) => TimeSpan.FromMilliseconds(Math.Ceiling(time.TotalMilliseconds));

    private static TimeSpan? Earliest(TimeSpan? first, TimeSpan? second) =>
        first is { } a && second is { } b ? (a < b ? a : b) : first ?? second;

    [LoggerMessage(LogLevel.Information, "Processing speed conditions changed: slowed for battery {OnBattery}, slowed for user activity {UserActive}")]
    private partial void LogConditions(bool onBattery, bool userActive);

    [LoggerMessage(LogLevel.Information, "Full speed override: {FullSpeed}")]
    private partial void LogFullSpeed(bool fullSpeed);
}
