using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.StatusBar;

namespace MediaFileClassifier.Ui.Processing;

/// <summary>
/// The status bar's overall progress of background processing (E05-S02), with why it is slow or waiting
/// (E05-S06). It's hidden when no job is left, and a click opens the processing queue.
/// </summary>
/// <param name="feed">The progress updates.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="panel">Opens the queue on click, where windows exist.</param>
/// <param name="jobs">Tells whether processing is paused.</param>
/// <param name="pause">Tells when processing is paused or resumed.</param>
/// <param name="limits">The processing level.</param>
/// <param name="post">Runs an action on the UI thread.</param>
public sealed class ProcessingStatusSegment(
    ProgressFeed feed,
    Localizer localizer,
    ProcessingPanelPresenter? panel = null,
    IJobSystem? jobs = null,
    ProcessingPause? pause = null,
    ProcessingLimitStatus? limits = null,
    Action<Action>? post = null) : IStatusBarContributor, IDisposable
{
    public const string SegmentId = "processing.progress";

    /// <summary>
    /// How long "slower while you work" has to apply before it shows, and how long it then stays, so it doesn't
    /// flicker as the user stops and starts.
    /// </summary>
    public static readonly TimeSpan InUseDelay = TimeSpan.FromSeconds(5);

    private readonly ProgressText text = new(localizer);
    private StatusBarSegment? segment;
    private bool inUseShown;
    private DateTimeOffset? inUseSince;
    private DateTimeOffset inUseShownAt;
    private ITimer? timer;

    /// <summary>
    /// Gets the text that shows, without the reason after it, or <see langword="null"/> when no work is left.
    /// </summary>
    public string? Text => segment is { IsVisible: true } ? segment.Text : null;

    /// <summary>
    /// Gets a value indicating whether all the work left waits for the schedule or another limit, or is paused, so nothing runs now.
    /// </summary>
    public bool IsWaiting { get; private set; }

    public void Register(StatusBarViewModel statusBar)
    {
        ArgumentNullException.ThrowIfNull(statusBar);

        segment = statusBar.Add(new StatusBarSegment(SegmentId, StatusBarSide.Right, 0) { IconKey = "Icon.Status.Pending", Command = panel is null ? null : new RelayCommand(panel.Show) });
        feed.Updated += (_, summary) => Show(summary);
        if (pause is not null)
        {
            pause.Changed += (_, _) => Show(feed.Current);
        }

        if (limits is not null)
        {
            limits.Changed += (_, _) => Show(feed.Current);
        }

        localizer.Changed += (_, _) => Show(feed.Current);
        Show(feed.Current);
    }

    public void Dispose() => timer?.Dispose();

    private void Show(ProgressSummary summary)
    {
        if (segment is null)
        {
            return;
        }

        IsWaiting = false;

        // Processing that waits for Resume counts its unfinished jobs, but nothing runs: say why it's idle.
        if (jobs?.Current?.IsPaused == true)
        {
            segment.IsVisible = true;
            segment.Text = localizer.Get("Processing_PausedStatus");
            segment.Extra = null;
            segment.ToolTip = localizer.Get("Processing_Paused");
            return;
        }

        segment.IsVisible = summary.ActiveJobCount > 0;
        var (main, extra, sentence) = Describe(summary);
        segment.Text = main;
        segment.Extra = extra;
        var details = text.Details(summary);
        segment.ToolTip = sentence is null || details is null
            ? details
            : string.Join(Environment.NewLine, sentence, localizer.Get("Limit_Status_Click"), details);
    }

    // The text, the reason a narrow window drops, and the sentence the tooltip says.
    private (string? Main, string? Extra, string? Sentence) Describe(ProgressSummary summary)
    {
        var all = text.Summary(summary);
        if (limits is null || summary.ActiveJobCount == 0 || limits.State.IsIgnored)
        {
            ForgetInUse();
            return (all, null, null);
        }

        var state = limits.State;
        var words = new LimitText(localizer, limits.Clock);
        var scheduler = jobs?.Current;
        bool RunsNow(JobProgress job) => scheduler?.IsRunNow(job.JobId) == true;

        // AI analysis the user or an import holds back doesn't wait for a limit.
        var blocked = scheduler is not null && (scheduler.IsPoolPaused(ResourcePool.Ai) || scheduler.IsPoolHeld(ResourcePool.Ai));
        if (blocked && summary.Jobs.All(ProcessingWork.IsOnlyAi))
        {
            IsWaiting = true;
            ForgetInUse();
            return (all, null, null);
        }

        var aiPending = summary.Jobs.Where(job => !RunsNow(job)).Sum(ProcessingWork.AiPending);
        if (limits.IsAiHeld && !blocked && aiPending > 0)
        {
            ForgetInUse();
            var held = words.HeldStatus(state);
            var sentence = words.Sentence(state, aiHeld: true);
            var others = summary.Jobs.Where(job => RunsNow(job) || !ProcessingWork.IsOnlyAi(job)).ToList();
            if (others.Count == 0)
            {
                IsWaiting = true;
                var items = localizer.Format(aiPending == 1 ? "Limit_Status_Items_One" : "Limit_Status_Items_Other", Format.Number(aiPending));
                return (localizer.Format("Limit_Status_Join", held, items), null, sentence);
            }

            // The time left of all jobs would count the held work, so only the other jobs are summed up.
            var running = text.Summary(new ProgressSummary(others, others.Count == 1 ? others[0].TimeRemaining : null));
            return (running, Suffix(held), sentence);
        }

        // With nothing for AI to do, the schedule changes nothing that runs.
        var files = limits.FilesState;
        var slowed = limits.IsLimited && files.Reason != ProcessingLimitReason.Schedule;
        if (slowed && files.Reason != ProcessingLimitReason.InUse)
        {
            ForgetInUse();
            return (all, Suffix(words.SlowStatus(files)), words.Sentence(files, aiHeld: false));
        }

        if (!ShowsInUse(slowed))
        {
            return (all, null, null);
        }

        var inUse = new ProcessingLimitState(ProcessingLevel.SlowDown, ProcessingLimitReason.InUse);
        return (all, Suffix(words.SlowStatus(inUse)), words.Sentence(inUse, aiHeld: false));

        static string Suffix(string reason) => "· " + reason;
    }

    // Whether "slower while you work" shows: after it has applied for a while, and then for at least that long.
    private bool ShowsInUse(bool applies)
    {
        if (!applies)
        {
            inUseSince = null;
            if (inUseShown && inUseShownAt + InUseDelay - limits!.Clock.GetUtcNow() is var stays && stays > TimeSpan.Zero)
            {
                Later(stays);
                return true;
            }

            inUseShown = false;
            return false;
        }

        if (inUseShown)
        {
            return true;
        }

        var now = limits!.Clock.GetUtcNow();
        inUseSince ??= now;
        var left = inUseSince.Value + InUseDelay - now;
        if (left > TimeSpan.Zero)
        {
            Later(left);
            return false;
        }

        inUseShown = true;
        inUseShownAt = now;
        return true;
    }

    private void ForgetInUse()
    {
        inUseSince = null;
        inUseShown = false;
    }

    private void Later(TimeSpan delay)
    {
        var run = post ?? (action => Avalonia.Threading.Dispatcher.UIThread.Post(action));
        timer ??= limits!.Clock.CreateTimer(_ => run(() => Show(feed.Current)), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        timer.Change(delay, Timeout.InfiniteTimeSpan);
    }
}
