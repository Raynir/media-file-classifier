using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Export;

/// <summary>
/// Where the metadata export is (E07-S08-T02): idle, running, or how the last one ended until the user is done with it.
/// The export dialog and the commands share one runner, so a dialog closed with "Run in background" can be opened again,
/// and the toast of a finished export has something to show (D928).
/// </summary>
public enum ExportRunState
{
    /// <summary>
    /// No export, or the user has dealt with the last one.
    /// </summary>
    Idle,

    /// <summary>
    /// The export job is queued or running.
    /// </summary>
    Running,

    /// <summary>
    /// The file was written.
    /// </summary>
    Done,

    /// <summary>
    /// The export failed; no file was written.
    /// </summary>
    Failed,

    /// <summary>
    /// The user cancelled the export.
    /// </summary>
    Cancelled,
}

/// <summary>
/// An export to run.
/// </summary>
/// <param name="Format">What to write.</param>
/// <param name="Options">What to export.</param>
/// <param name="DestinationPath">The file to create or replace.</param>
/// <param name="ItemCount">How many items the dialog said it would export.</param>
public sealed record ExportRun(ExportFormat Format, LibraryPackageOptions Options, string DestinationPath, int ItemCount);

/// <summary>
/// Starts the metadata export job, follows it, and says so with a toast when the dialog isn't open to say it.
/// </summary>
/// <param name="sender">Sends the export command.</param>
/// <param name="exports">Progress and outcome of the export.</param>
/// <param name="notifications">Shows toasts.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="platform">Shows the file in the file manager.</param>
/// <param name="jobs">Reports finished jobs, or <see langword="null"/> where there are no jobs.</param>
/// <param name="jobSystem">Cancels the job, or <see langword="null"/> where there are no jobs.</param>
/// <param name="clock">Times the estimate of the time left.</param>
/// <param name="post">Runs work on the UI thread; <see langword="null"/> for the UI dispatcher.</param>
/// <param name="logger">Logger.</param>
public sealed partial class MetadataExportRunner(
    ISender sender,
    PackageExports exports,
    INotificationService notifications,
    Localizer localizer,
    IPlatformServices platform,
    IJobProgress? jobs = null,
    IJobSystem? jobSystem = null,
    TimeProvider? clock = null,
    Action<Action>? post = null,
    ILogger<MetadataExportRunner>? logger = null)
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Action<Action> post = post ?? (action => UiDispatch.Post(action));
    private readonly ILogger log = logger ?? NullLogger<MetadataExportRunner>.Instance;
    private readonly object gate = new();
    private Id<ProcessingJob>? jobId;
    private readonly List<JobFinishedEventArgs> finishedEarly = [];
    private long startedAt;
    private int attached;

    /// <summary>
    /// Raised on the UI thread when the state, the progress or the result changes.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets where the export is.
    /// </summary>
    public ExportRunState State { get; private set; }

    /// <summary>
    /// Gets the export that runs or ended last.
    /// </summary>
    public ExportRun? Run { get; private set; }

    /// <summary>
    /// Gets how many items were written, while it runs.
    /// </summary>
    public int ItemsWritten { get; private set; }

    /// <summary>
    /// Gets how many items it writes, while it runs.
    /// </summary>
    public int ItemCount { get; private set; }

    /// <summary>
    /// Gets what was written, when it is done.
    /// </summary>
    public LibraryPackageResult? Result { get; private set; }

    /// <summary>
    /// Gets why it failed, when it failed.
    /// </summary>
    public ExportFailure? Failure { get; private set; }

    /// <summary>
    /// Gets the error text of the failure, English, for the log and Copy details.
    /// </summary>
    public string? FailureDetail { get; private set; }

    /// <summary>
    /// Gets or sets whether the export dialog is open, which says it with its own states: no toast then.
    /// </summary>
    public bool IsDialogOpen { get; set; }

    /// <summary>
    /// Gets the estimated time left, or <see langword="null"/> before there is enough progress to tell.
    /// </summary>
    public TimeSpan? TimeLeft
    {
        get
        {
            var fraction = ItemCount == 0 ? 0 : (double)ItemsWritten / ItemCount;
            if (State != ExportRunState.Running || fraction < 0.05 || fraction >= 1)
            {
                return null;
            }

            var elapsed = clock.GetElapsedTime(startedAt);
            return TimeSpan.FromTicks((long)(elapsed.Ticks * (1 - fraction) / fraction));
        }
    }

    /// <summary>
    /// Starts listening to the export and the job system. Calling it again does nothing.
    /// </summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref attached, 1) == 0)
        {
            exports.Changed += OnExportsChanged;
            if (jobs is not null)
            {
                jobs.JobFinished += OnJobFinished;
                jobs.JobCancelled += OnJobFinished;
            }
        }
    }

    /// <summary>
    /// Starts an export.
    /// </summary>
    /// <param name="run">What to export, and where.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it started, and why not.</returns>
    public async Task<ExportPackageOutcome> StartAsync(ExportRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        Start();

        if (State == ExportRunState.Running)
        {
            return ExportPackageOutcome.Busy;
        }

        var result = await sender.Send(new ExportPackageCommand(run.Options, run.DestinationPath, run.Format), cancellationToken);
        if (result.Outcome != ExportPackageOutcome.Started)
        {
            return result.Outcome;
        }

        JobFinishedEventArgs? early;
        lock (gate)
        {
            jobId = result.JobId;
            early = finishedEarly.Find(finished => finished.Progress.JobId == result.JobId);
            finishedEarly.Clear();
            startedAt = clock.GetTimestamp();
            Run = run;
            ItemsWritten = 0;
            ItemCount = run.ItemCount;
            Result = null;
            Failure = null;
            FailureDetail = null;
            State = ExportRunState.Running;
        }

        RaiseChanged();

        // A small export can end before this call has recorded its job: its finish was kept, and is applied now.
        if (early is not null)
        {
            OnJobFinished(this, early);
        }

        return ExportPackageOutcome.Started;
    }

    /// <summary>
    /// Cancels the running export; the job's end brings the state to <see cref="ExportRunState.Cancelled"/>.
    /// </summary>
    /// <returns>A task that completes when the job was asked to stop.</returns>
    public async Task CancelAsync()
    {
        if (State != ExportRunState.Running || jobId is not { } id || jobSystem?.Current is not { } scheduler)
        {
            return;
        }

        await scheduler.CancelJobAsync(id).ConfigureAwait(true);
    }

    /// <summary>
    /// Forgets how the last export ended, once the user has seen it.
    /// </summary>
    public void Acknowledge()
    {
        if (State is ExportRunState.Running or ExportRunState.Idle)
        {
            return;
        }

        lock (gate)
        {
            State = ExportRunState.Idle;
        }

        RaiseChanged();
    }

    /// <summary>
    /// Shows the exported file in the file manager.
    /// </summary>
    /// <returns>A task that completes when the file manager was asked.</returns>
    public async Task RevealAsync()
    {
        if (Run?.DestinationPath is not { } path || !platform.CanRevealInFileExplorer)
        {
            return;
        }

        var folder = Path.GetDirectoryName(path)!;
        try
        {
            await platform.RevealInFileExplorerAsync(new FileLocation(new FolderHandle(folder, Path.GetFileName(folder)), Path.GetFileName(path)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRevealFailed(log, ex);
        }
    }

    private void OnExportsChanged(object? sender, EventArgs e)
    {
        var progress = exports.Progress;
        if (progress is null)
        {
            return;
        }

        lock (gate)
        {
            if (State != ExportRunState.Running)
            {
                return;
            }

            ItemsWritten = progress.ItemsWritten;
            ItemCount = progress.ItemCount;
        }

        post(RaiseChanged);
    }

    private void OnJobFinished(object? sender, JobFinishedEventArgs e)
    {
        lock (gate)
        {
            if (State != ExportRunState.Running || e.Progress.JobId != jobId)
            {
                if (State != ExportRunState.Running && e.Progress.Type == PackageExportJobs.Job)
                {
                    // Not started yet as far as this runner knows (StartAsync is still recording the job): keep it.
                    finishedEarly.Add(e);
                }

                return;
            }

            switch (e.State)
            {
                case ProcessingJobState.Completed when exports.LastOutcome is { Result: { } result }:
                    Result = result;
                    ItemsWritten = ItemCount = result.ItemCount;
                    State = ExportRunState.Done;
                    break;
                case ProcessingJobState.Completed or ProcessingJobState.Failed:
                    FailureDetail = exports.LastOutcome?.Error ?? "The export failed.";
                    Failure = ExportFailures.Classify(FailureDetail);
                    State = ExportRunState.Failed;
                    break;
                case ProcessingJobState.Cancelled:
                    State = ExportRunState.Cancelled;
                    break;
                default:
                    return;
            }
        }

        post(() =>
        {
            RaiseChanged();
            NotifyFinished(NotificationLibrary.From(e.Library));
        });
    }

    private void NotifyFinished(NotificationLibrary? library)
    {
        // With the dialog open the result is only kept in the history (D1345).
        switch (State)
        {
            case ExportRunState.Done when Result is { } result:
                notifications.Notify(new Notification(
                    localizer.Plural("Export_Done_Toast", result.ItemCount, Format.Number(result.ItemCount), Format.FileSize(result.SizeBytes)),
                    NotificationSeverity.Success,
                    NotificationAction.ShowFile(localizer.Get("Export_ShowInFolder"), Run!.DestinationPath),
                    AlwaysShow: true)
                {
                    Kept = true,
                    Library = library,
                    IsSeen = IsDialogOpen,
                    Title = localizer.Get("SystemNotification_ExportDone"),
                    Details = localizer.Plural("SystemNotification_Export", result.ItemCount, Format.Number(result.ItemCount), Format.FileSize(result.SizeBytes)),
                    Duration = clock.GetElapsedTime(startedAt),
                });
                break;
            case ExportRunState.Failed:
                notifications.Notify(new Notification(
                    localizer.Format("Export_Failed_Toast", localizer.Get(ExportFailures.Key(Failure ?? ExportFailure.Other))),
                    NotificationSeverity.Error,
                    new NotificationAction(localizer.Get("Export_Failed_Details"), ExportMetadataCommands.ShowDetails),
                    Sticky: true)
                {
                    Library = library,
                    IsSeen = IsDialogOpen,
                    Title = localizer.Get("SystemNotification_ExportFailed"),
                    Details = localizer.Get(ExportFailures.Key(Failure ?? ExportFailure.Other)),
                });
                break;
        }
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't show the exported file in the file manager")]
    private static partial void LogRevealFailed(ILogger logger, Exception exception);
}
