using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.Ui.Processing;

/// <summary>
/// The processing level as the UI shows it (E05-S06): the limiter's state, told on the UI thread and kept
/// while one library closes and the next one opens, so a text doesn't flash "full speed" in between.
/// </summary>
public sealed class ProcessingLimitStatus : IDisposable
{
    private static readonly TimeSpan SwitchPoll = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan SwitchPatience = TimeSpan.FromSeconds(5);

    private readonly IProcessingLimits? limits;
    private readonly IJobSystem? jobs;
    private readonly ProgressFeed? feed;
    private readonly Action<Action> post;
    private readonly IPowerStatus? power;
    private readonly ISettingsStore? settings;
    private ITimer? timer;
    private DateTimeOffset? heldSince;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessingLimitStatus"/> class.
    /// </summary>
    /// <param name="limits">The level, when the platform has one.</param>
    /// <param name="jobs">The open library's scheduler, to tell a library switch from a real change.</param>
    /// <param name="feed">Progress updates, which also come when a library opens.</param>
    /// <param name="clock">Time, for the wait during a switch and for showing times.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    /// <param name="power">Whether the computer runs on battery.</param>
    /// <param name="settings">The levels, to name what else slows the files during the schedule.</param>
    public ProcessingLimitStatus(
        IProcessingLimits? limits = null,
        IJobSystem? jobs = null,
        ProgressFeed? feed = null,
        TimeProvider? clock = null,
        Action<Action>? post = null,
        IPowerStatus? power = null,
        ISettingsStore? settings = null)
    {
        this.power = power;
        this.settings = settings;
        this.limits = limits;
        this.jobs = jobs;
        this.feed = feed;
        Clock = clock ?? TimeProvider.System;
        this.post = post ?? (action => Dispatcher.UIThread.Post(action));
        State = limits?.Current ?? ProcessingLimitState.FullSpeed;
        if (limits is not null)
        {
            limits.Changed += OnLimitsChanged;
        }

        if (feed is not null)
        {
            feed.Updated += OnProgress;
        }
    }

    /// <summary>
    /// Raised on the UI thread when <see cref="State"/> changes.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets the level to show.
    /// </summary>
    public ProcessingLimitState State { get; private set; }

    /// <summary>
    /// Gets the clock, whose time zone the times are shown in.
    /// </summary>
    public TimeProvider Clock { get; }

    /// <summary>
    /// Gets a value indicating whether AI analysis is held by a limit.
    /// </summary>
    public bool IsAiHeld => State is { Level: ProcessingLevel.PauseAi, IsIgnored: false };

    /// <summary>
    /// Gets a value indicating whether a limit slows or holds the work.
    /// </summary>
    public bool IsLimited => State.Level != ProcessingLevel.FullSpeed && !State.IsIgnored;

    /// <summary>
    /// Gets the state as it affects the file and thumbnail work. It differs from <see cref="State"/> when the schedule
    /// is the reason but the battery or the user's input slows the files too: that other limit is the reason then.
    /// </summary>
    public ProcessingLimitState FilesState
    {
        get
        {
            if (State is not { Reason: ProcessingLimitReason.Schedule, FilesAtFullSpeed: false })
            {
                return State;
            }

            var onBattery = power?.Source == PowerSource.Battery
                && settings?.Get(ThrottlingSettings.OnBattery) != ProcessingLevel.FullSpeed;
            var reason = onBattery ? ProcessingLimitReason.Battery : ProcessingLimitReason.InUse;
            return new ProcessingLimitState(ProcessingLevel.SlowDown, reason);
        }
    }

    /// <summary>
    /// Runs at full speed until the queue is empty.
    /// </summary>
    public void IgnoreLimits() => limits?.IgnoreLimits();

    /// <summary>
    /// Ends <see cref="IgnoreLimits"/>.
    /// </summary>
    public void UseLimitsAgain() => limits?.UseLimitsAgain();

    /// <summary>
    /// Reads the level again.
    /// </summary>
    public void Refresh()
    {
        var next = limits?.Current ?? ProcessingLimitState.FullSpeed;

        // A library switch stops the limiter before it starts it again: no library for a moment isn't full speed.
        if (jobs is not null && jobs.Current is null && Restricts(State) && !Restricts(next))
        {
            heldSince ??= Clock.GetUtcNow();
            if (Clock.GetUtcNow() - heldSince < SwitchPatience)
            {
                timer ??= Clock.CreateTimer(_ => post(Refresh), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                timer.Change(SwitchPoll, Timeout.InfiniteTimeSpan);
                return;
            }
        }

        heldSince = null;
        if (next != State)
        {
            State = next;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (limits is not null)
        {
            limits.Changed -= OnLimitsChanged;
        }

        if (feed is not null)
        {
            feed.Updated -= OnProgress;
        }

        timer?.Dispose();
    }

    private static bool Restricts(ProcessingLimitState state) => state.Level != ProcessingLevel.FullSpeed || state.IsIgnored;

    private void OnLimitsChanged(object? sender, EventArgs e) => post(Refresh);

    private void OnProgress(object? sender, ProgressSummary summary) => Refresh();
}
