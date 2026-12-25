using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.StatusBar;
using MediaFileClassifier.Ui.ViewModels.Processing;
using MediaFileClassifier.Ui.Views;
using MediaFileClassifier.UseCases.Analysis.Pipeline;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Processing.GetProcessingQueue;
using MediatR;

namespace MediaFileClassifier.Ui.Tests.Processing;

/// <summary>
/// How the UI shows the processing limits and schedule (E05-S06): the status bar, the queue, the toast.
/// </summary>
public sealed class ProcessingLimitTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 26, 18, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset TenPm = new(2026, 12, 26, 22, 0, 0, TimeSpan.Zero);

    private readonly ManualClock clock = new(Start, TimeZoneInfo.Utc);
    private readonly FakeProcessingLimits limits = new();
    private readonly FakePowerStatus power = new();
    private readonly PausedJobSystem jobs = new();
    private readonly FakeJobProgress progress = new();
    private readonly ProgressFeed feed;
    private readonly ProcessingPause pause;
    private readonly ProcessingLimitStatus status;

    public ProcessingLimitTests()
    {
        jobs.Resume();
        feed = new ProgressFeed(progress, clock, action => action());
        pause = new ProcessingPause(feed, jobs, action => action());
        status = new ProcessingLimitStatus(limits, jobs, feed, clock, action => action(), power);
    }

    private static string TenPmText => TenPm.ToString("t", CultureInfo.CurrentCulture);

    public void Dispose()
    {
        status.Dispose();
        pause.Dispose();
        feed.Dispose();
    }

    [Fact]
    public void Status_WhileALibrarySwitches_KeepsTheLimit_ThenAcceptsFullSpeed()
    {
        var switching = new SwitchingJobSystem { Current = jobs };
        using var kept = new ProcessingLimitStatus(limits, switching, clock: clock, post: action => action());
        limits.Set(ProcessingLevel.SlowDown, ProcessingLimitReason.Battery);

        switching.Current = null;
        limits.Set(ProcessingLevel.FullSpeed);
        Assert.True(kept.IsLimited);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(kept.IsLimited);

        clock.Advance(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(kept.IsLimited);
    }

    [Fact]
    public void Status_WithALibraryOpen_FollowsAtOnce()
    {
        limits.Set(ProcessingLevel.PauseAi, ProcessingLimitReason.Battery);
        Assert.True(status.IsAiHeld);

        limits.Set(ProcessingLevel.FullSpeed);
        Assert.False(status.IsAiHeld);
    }

    [Fact]
    public void Segment_AiHeldAlone_SaysWhenAndHowMany()
    {
        var segment = Segment();
        limits.Set(ProcessingLevel.PauseAi, ProcessingLimitReason.Schedule, TenPm);

        Show(Analysis(1204));

        Assert.Equal($"AI analysis waits until {TenPmText} · {Format.Number(1204)} items", segment.Text);
        Assert.Null(segment.Extra);
        Assert.StartsWith($"AI analysis waits until {TenPmText}.{Environment.NewLine}Click for the processing queue.", segment.ToolTip, StringComparison.Ordinal);
    }

    [Fact]
    public void Segment_AiHeldWhileImporting_AddsTheReasonAfterTheImport()
    {
        var segment = Segment();
        limits.Set(ProcessingLevel.PauseAi, ProcessingLimitReason.Battery);

        Show(Import(), Analysis(3));

        Assert.StartsWith("Fingerprinting", segment.Text, StringComparison.Ordinal);
        Assert.Equal("· AI analysis paused on battery", segment.Extra);
    }

    [Theory]
    [InlineData(ProcessingLevel.PauseAi, ProcessingLimitReason.Battery, "· slower on battery")]
    [InlineData(ProcessingLevel.PauseAi, ProcessingLimitReason.Schedule, null)]
    [InlineData(ProcessingLevel.SlowDown, ProcessingLimitReason.Battery, "· slower on battery")]
    public void Segment_WithoutAiWork_SaysOnlyWhatAffectsIt(ProcessingLevel level, ProcessingLimitReason reason, string? expected)
    {
        var segment = Segment();
        limits.Set(level, reason, TenPm);

        Show(Import());

        Assert.Equal(expected, segment.Extra);
    }

    [Fact]
    public void Segment_SlowedByUse_ShowsAfterFiveSecondsAndStaysAsLong()
    {
        var segment = Segment();
        Show(Import());

        limits.Set(ProcessingLevel.SlowDown, ProcessingLimitReason.InUse);
        Assert.Null(segment.Extra);
        clock.Advance(ProcessingStatusSegment.InUseDelay);
        Assert.Equal("· slower while you work", segment.Extra);

        limits.Set(ProcessingLevel.FullSpeed);
        Assert.Equal("· slower while you work", segment.Extra);
        clock.Advance(ProcessingStatusSegment.InUseDelay);
        Assert.Null(segment.Extra);
    }

    [Fact]
    public void Panel_AiHeld_OffersRunNow_ThenUseLimitsAgain()
    {
        var panel = Panel();
        var analysis = Analysis(5);
        limits.Set(ProcessingLevel.PauseAi, ProcessingLimitReason.Schedule, TenPm);
        Open(panel, analysis);

        Assert.True(panel.ShowLimitBanner);
        Assert.Equal($"AI analysis waits until {TenPmText}.", panel.LimitSentence);
        Assert.Equal("Run now", panel.LimitButtonText);
        Assert.Equal("Run AI analysis now", panel.LimitButtonName);
        Assert.StartsWith($"Waits until {TenPmText}", Assert.Single(panel.Queued).Detail, StringComparison.Ordinal);

        panel.ToggleLimitsCommand.Execute(null);

        Assert.Equal("Running at full speed until the queue is empty.", panel.LimitSentence);
        Assert.Equal("Use limits again", panel.LimitButtonText);
        Assert.DoesNotContain("Waits", Assert.Single(panel.Queued).Detail, StringComparison.Ordinal);

        panel.ToggleLimitsCommand.Execute(null);
        Assert.Equal("Run now", panel.LimitButtonText);
    }

    [Fact]
    public void Panel_Slowed_OffersFullSpeedNow()
    {
        var panel = Panel();
        limits.Set(ProcessingLevel.SlowDown, ProcessingLimitReason.InUse);
        Open(panel, Analysis(5));

        Assert.Equal("Processing is slower while you use the computer.", panel.LimitSentence);
        Assert.Equal("Full speed now", panel.LimitButtonText);
    }

    [Fact]
    public async Task RunNowJob_IsNotCountedAsHeld()
    {
        var segment = Segment();
        var panel = Panel();
        var analysis = Analysis(5);
        limits.Set(ProcessingLevel.PauseAi, ProcessingLimitReason.Schedule, TenPm);
        Open(panel, analysis);

        await jobs.RunNowAsync(analysis.JobId, TestContext.Current.CancellationToken);

        Assert.False(panel.ShowLimitBanner);
        Assert.DoesNotContain("waits", segment.Text, StringComparison.Ordinal);
        Assert.Null(segment.Extra);
    }

    [Theory]
    [InlineData(PowerSource.Battery, "· slower on battery", "Processing is slower on battery.")]
    [InlineData(PowerSource.Mains, "· slower while you work", "Processing is slower while you use the computer.")]
    public void ScheduleAlsoSlowingFiles_SaysTheOtherLimit(PowerSource source, string extra, string sentence)
    {
        power.Set(source);
        var segment = Segment();
        var panel = Panel();
        limits.Set(ProcessingLevel.PauseAi, ProcessingLimitReason.Schedule, TenPm, filesAtFullSpeed: false);

        Open(panel, Import());
        clock.Advance(ProcessingStatusSegment.InUseDelay);

        Assert.Equal(extra, segment.Extra);
        Assert.Equal(sentence, panel.LimitSentence);
        Assert.Equal("Full speed now", panel.LimitButtonText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AiPausedOrHeldByImport_DoesNotSayItWaitsForALimit(bool heldByImport)
    {
        var segment = Segment();
        limits.Set(ProcessingLevel.PauseAi, ProcessingLimitReason.Schedule, TenPm);
        if (heldByImport)
        {
            jobs.SetHeld(true);
        }
        else
        {
            jobs.PausePool(ResourcePool.Ai);
        }

        Show(Analysis(5));
        var notifications = new Recorded();
        new HeldAnalysisNotifier(status, notifications, Localizer.Current, jobs).Queued(Id<ProcessingJob>.New(), 3);

        Assert.DoesNotContain("waits", segment.Text, StringComparison.Ordinal);
        Assert.Null(segment.Extra);
        Assert.Empty(notifications.All);
    }

    [Fact]
    public async Task Toast_RunNowAfterTheLibrarySwitched_DoesNothing()
    {
        var switching = new SwitchingJobSystem { Current = jobs };
        var notifications = new Recorded();
        limits.Set(ProcessingLevel.PauseAi, ProcessingLimitReason.Battery);
        new HeldAnalysisNotifier(status, notifications, Localizer.Current, switching).Queued(Id<ProcessingJob>.New(), 3);

        switching.Current = new PausedJobSystem();
        await Assert.Single(notifications.All).Action!.Run!();
        switching.Current = null;
        await Assert.Single(notifications.All).Action!.Run!();

        Assert.Empty(jobs.RunNowJobs);
    }

    [Theory]
    [InlineData(1200, true)]
    [InlineData(900, false)]
    public Task StatusBar_DropsTheReasonWhenNarrow(double width, bool shown) => TestApp.RunAsync(() =>
    {
        var bar = new StatusBarViewModel([]);
        var segment = bar.Add(new StatusBarSegment("test", StatusBarSide.Right, 0));
        segment.Text = "Analyzing";
        segment.Extra = "· slower on battery";
        segment.IsVisible = true;
        var window = new Window { Width = width, Height = 100, Content = new StatusBarView { DataContext = bar } };
        window.Show();
        for (var pass = 0; pass < 5; pass++)
        {
            Dispatcher.UIThread.RunJobs();
        }

        var extra = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), block => block.Classes.Contains("Extra"));
        Assert.Equal(shown, extra.IsEffectivelyVisible);
        window.Close();
    });

    [Fact]
    public void Panel_PausedByTheUser_ShowsOnlyThePausedBanner()
    {
        var panel = Panel();
        limits.Set(ProcessingLevel.PauseAi, ProcessingLimitReason.Battery);
        Open(panel, Analysis(5));

        jobs.Pause();

        Assert.True(panel.ShowPausedBanner);
        Assert.False(panel.ShowLimitBanner);
    }

    [Theory]
    [InlineData(1, "Analysis of 1 item will start when you're on mains power.")]
    [InlineData(12, "Analysis of 12 items will start when you're on mains power.")]
    public async Task Toast_AiHeld_SaysWhen_AndRunsOnlyThatJob(int count, string expected)
    {
        var notifications = new Recorded();
        var notifier = new HeldAnalysisNotifier(status, notifications, Localizer.Current, jobs);
        var jobId = Id<ProcessingJob>.New();
        limits.Set(ProcessingLevel.PauseAi, ProcessingLimitReason.Battery);

        notifier.Queued(jobId, count);

        var toast = Assert.Single(notifications.All);
        Assert.Equal(expected, toast.Message);
        Assert.True(toast.AlwaysShow);
        Assert.Equal("Run now", toast.Action!.Label);
        await toast.Action.Run!();
        Assert.Equal(jobId, Assert.Single(jobs.RunNowJobs));
    }

    [Theory]
    [InlineData(ProcessingLevel.SlowDown, false)]
    [InlineData(ProcessingLevel.FullSpeed, false)]
    [InlineData(ProcessingLevel.PauseAi, true)]
    public void Toast_NotHeldByALimit_IsNotShown(ProcessingLevel level, bool pausedByUser)
    {
        var notifications = new Recorded();
        limits.Set(level, ProcessingLimitReason.Battery);
        if (pausedByUser)
        {
            jobs.Pause();
        }

        new HeldAnalysisNotifier(status, notifications, Localizer.Current, jobs).Queued(Id<ProcessingJob>.New(), 3);

        Assert.Empty(notifications.All);
    }

    [Fact]
    public void Announcement_SaysTheFirstReasonAtOnce_AndTheNextAfterAMinute()
    {
        var said = new List<string?>();
        using var announcement = new ThrottledAnnouncement(clock, action => action(), said.Add);

        announcement.Set("one");
        announcement.Set("two");
        announcement.Set("three");
        Assert.Equal(["one"], said);

        clock.Advance(ThrottledAnnouncement.Interval);
        Assert.Equal(["one", "three"], said);
    }

    private static JobProgress Analysis(int pending) => new(
        Id<ProcessingJob>.New(), AnalysisStages.AnalysisJob, "Analyze", [new StageProgress(AnalysisStages.Item, pending, 0, 0, false)], null);

    private static JobProgress Import() => new(
        Id<ProcessingJob>.New(), "import", "Import photos", [new StageProgress("import.fingerprint", 340, 100, 0, false)], null);

    private StatusBarSegment Segment()
    {
        var bar = new StatusBarViewModel([new ProcessingStatusSegment(feed, Localizer.Current, jobs: jobs, pause: pause, limits: status, post: action => action())]);
        return Assert.Single(bar.Right);
    }

    private void Show(params JobProgress[] summary)
    {
        progress.Set(new ProgressSummary(summary, null));
        clock.Advance(ProgressFeed.Interval);
    }

    private ProcessingPanelViewModel Panel() => new(
        queue, feed, Localizer.Current, jobs: jobs, pause: pause, limits: status, post: action => action());

    private readonly QueueSender queue = new();

    private void Open(ProcessingPanelViewModel panel, JobProgress job)
    {
        Show(job);
        queue.Queue = new ProcessingQueue(
            [new QueueJob(job.JobId, job.Type, job.Description, ProcessingJobState.Queued, Start, null, null, job.Stages[0].Total, 0, 0, job.Stages[0].Pending)],
            []);
        panel.Attach();
        Assert.True(panel.RefreshAsync(TestContext.Current.CancellationToken).IsCompletedSuccessfully);
    }

    private sealed class Recorded : INotificationService
    {
        public List<Notification> All { get; } = [];

        public void Notify(Notification notification) => All.Add(notification);
    }

    private sealed class SwitchingJobSystem : IJobSystem
    {
        public IJobScheduler? Current { get; set; }

        public Task<IJobScheduler> StartAsync(IOpenLibrary library, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task StopAsync() => Task.CompletedTask;

        public Task<int> CountPendingAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    private sealed class QueueSender : ISender
    {
        public ProcessingQueue Queue { get; set; } = new([], []);

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            Task.FromResult((TResponse)(object)Queue);

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest => Task.CompletedTask;

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => Task.FromResult<object?>(null);

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
