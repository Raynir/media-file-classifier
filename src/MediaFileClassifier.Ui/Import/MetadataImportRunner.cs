using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.WaitingImport;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Import;

/// <summary>
/// Where the metadata import is (E07-S09): idle, running, or how the last one ended until the user is done with it.
/// </summary>
public enum ImportRunState
{
    /// <summary>No import, or the user has dealt with the last one.</summary>
    Idle,

    /// <summary>The import job is queued or running.</summary>
    Running,

    /// <summary>The package was imported.</summary>
    Done,

    /// <summary>The import failed; <see cref="MetadataImportRunner.Outcome"/> says whether the library changed.</summary>
    Failed,

    /// <summary>The import was cancelled; the library is as it was.</summary>
    Cancelled,
}

/// <summary>
/// Starts the metadata import job, follows it, and says so with a toast when the dialog isn't open to say it. Its
/// members are used on the UI thread; the events of the job and of <see cref="PackageImports"/> are posted there.
/// A cancelled job raises no finished event and leaves no outcome, so the runner looks the job up: a job that is no
/// longer unfinished and left no new outcome was cancelled.
/// </summary>
/// <param name="sender">Sends the import command.</param>
/// <param name="imports">Progress and outcome of the import.</param>
/// <param name="notifications">Shows toasts.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="jobs">Reports the jobs, or <see langword="null"/> where there are no jobs.</param>
/// <param name="jobSystem">Cancels the job, or <see langword="null"/> where there are no jobs.</param>
/// <param name="session">Holds the open library, or <see langword="null"/> where there's none.</param>
/// <param name="post">Runs work on the UI thread; <see langword="null"/> for the UI dispatcher.</param>
/// <param name="logger">Logger.</param>
/// <param name="unfinished">Lists the unfinished jobs; <see langword="null"/> for the open library's. For tests.</param>
/// <param name="clock">Times the work, or <see langword="null"/> for the system clock.</param>
public sealed partial class MetadataImportRunner(
    ISender sender,
    PackageImports imports,
    INotificationService notifications,
    Localizer localizer,
    IJobProgress? jobs = null,
    IJobSystem? jobSystem = null,
    ILibrarySession? session = null,
    Action<Action>? post = null,
    ILogger<MetadataImportRunner>? logger = null,
    Func<Task<IReadOnlyList<(Id<ProcessingJob> Id, string Type)>>>? unfinished = null,
    TimeProvider? clock = null)
{
    private readonly Action<Action> post = post ?? (action => UiDispatch.Post(action));
    private readonly ILogger log = logger ?? NullLogger<MetadataImportRunner>.Instance;
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private long startedAt;
    private PackageImportOutcome? before;
    private Id<ProcessingJob>? jobId;
    private int runs;
    private bool starting;
    private bool attached;

    /// <summary>
    /// Raised on the UI thread when the state or the progress changes.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets where the import is.
    /// </summary>
    public ImportRunState State { get; private set; }

    /// <summary>
    /// Gets the package of the import that runs or ended last.
    /// </summary>
    public string PackagePath { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the progress of the running import; <see langword="null"/> before the job starts.
    /// </summary>
    public PackageImportProgress? Progress => State == ImportRunState.Running ? imports.Progress : null;

    /// <summary>
    /// Gets how the import ended, when it's <see cref="ImportRunState.Done"/> or <see cref="ImportRunState.Failed"/>.
    /// </summary>
    public PackageImportOutcome? Outcome { get; private set; }

    /// <summary>
    /// Gets whether the user asked to cancel and the job hasn't stopped yet.
    /// </summary>
    public bool IsCancelling { get; private set; }

    /// <summary>
    /// Gets or sets whether the import dialog is open, which says it with its own states: no toast then.
    /// </summary>
    public bool IsDialogOpen { get; set; }

    /// <summary>
    /// Gets or sets what opens the report of the last import. The navigation hook of the Report page: while it's
    /// <see langword="null"/>, "Open report" isn't offered anywhere.
    /// </summary>
    public Action? OpenReport { get; set; }

    /// <summary>
    /// Starts listening to the import and the job system. Calling it again does nothing.
    /// </summary>
    public void Start()
    {
        if (attached)
        {
            return;
        }

        attached = true;
        imports.Changed += (_, _) => post(() => _ = SyncAsync());
        if (jobs is not null)
        {
            jobs.Changed += (_, _) => post(() => _ = SyncAsync());
            jobs.JobFinished += (_, e) => post(() => _ = SyncAsync(e));
        }

        if (session is not null)
        {
            // The library's unfinished import may have reported already, before this event: look again.
            session.CurrentChanged += (_, _) => post(() =>
            {
                Reset();
                _ = SyncAsync(libraryOpened: true);
            });
        }
    }

    /// <summary>
    /// Starts an import.
    /// </summary>
    /// <param name="packagePath">The package file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it started, and why not.</returns>
    public async Task<ImportPackageResult> StartAsync(string packagePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        Start();

        if (State == ImportRunState.Running || starting)
        {
            return new(ImportPackageOutcome.Busy);
        }

        starting = true;
        ImportPackageResult result;
        try
        {
            before = imports.LastOutcome;
            result = await sender.Send(new ImportPackageCommand(packagePath), cancellationToken);
        }
        finally
        {
            starting = false;
        }

        if (result.Outcome != ImportPackageOutcome.Started)
        {
            return result;
        }

        Begin(packagePath, result.JobId);

        // A small import can end before this call has recorded its job.
        await SyncAsync();
        return result;
    }

    /// <summary>
    /// Cancels the running import. From <see cref="PackageImportStage.Finishing"/> on it can't be cancelled.
    /// </summary>
    /// <returns>A task that completes when the job has stopped, or couldn't be cancelled.</returns>
    public async Task CancelAsync()
    {
        if (State != ImportRunState.Running || IsCancelling || jobId is not { } id || jobSystem?.Current is not { } scheduler)
        {
            return;
        }

        var run = runs;
        IsCancelling = true;
        RaiseChanged();
        var cancelled = false;
        try
        {
            cancelled = await scheduler.CancelJobAsync(id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCancelFailed(log, ex);
        }
        finally
        {
            if (run == runs)
            {
                IsCancelling = false;
                if (cancelled && State == ImportRunState.Running)
                {
                    End(ImportRunState.Cancelled, null);
                }
                else
                {
                    RaiseChanged();
                }
            }
        }
    }

    /// <summary>
    /// Forgets how the last import ended, once the user has seen it.
    /// </summary>
    public void Acknowledge()
    {
        if (State is ImportRunState.Running or ImportRunState.Idle)
        {
            return;
        }

        State = ImportRunState.Idle;
        Outcome = null;
        RaiseChanged();
    }

    private void Begin(string packagePath, Id<ProcessingJob>? id)
    {
        runs++;
        jobId = id;
        PackagePath = packagePath;
        Outcome = null;
        IsCancelling = false;
        startedAt = this.clock.GetTimestamp();
        State = ImportRunState.Running;
        RaiseChanged();
    }

    // Another library, or none: a running import stops with its library and runs again when that one is opened.
    private void Reset()
    {
        runs++;
        jobId = null;
        Outcome = null;
        IsCancelling = false;
        State = ImportRunState.Idle;
        RaiseChanged();
    }

    private async Task SyncAsync(JobFinishedEventArgs? finished = null, bool libraryOpened = false)
    {
        try
        {
            if (State != ImportRunState.Running)
            {
                // The job of a library opened again runs without having been started here.
                // Read before the lookup: the job can end during it, and its outcome must not count as an earlier one.
                var prior = imports.LastOutcome;
                var asked = runs;
                if (State == ImportRunState.Idle && !starting && (libraryOpened || imports.Progress is not null)
                    && await FindJobAsync(libraryOpened) is { } found && asked == runs && State == ImportRunState.Idle)
                {
                    before = prior;
                    Begin(found.PackagePath, found.Id);
                    await SyncAsync();
                }

                return;
            }

            var run = runs;
            if (EndWithOutcome())
            {
                return;
            }

            RaiseChanged();
            if (jobId is not { } id || jobSystem?.Current is not { } scheduler || (finished is null && imports.Progress is not null))
            {
                return;
            }

            var jobsLeft = await UnfinishedAsync(scheduler);
            if (run != runs || State != ImportRunState.Running || EndWithOutcome() || jobsLeft.Any(job => job.Id == id))
            {
                return;
            }

            End(finished?.Progress.JobId == id && finished.State == ProcessingJobState.Failed ? ImportRunState.Failed : ImportRunState.Cancelled, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The library can close under the lookup; the next event or Reset says where the import is.
            LogSyncFailed(log, ex);
        }
    }

    private async Task<IReadOnlyList<(Id<ProcessingJob> Id, string Type)>> UnfinishedAsync(IJobScheduler scheduler) =>
        unfinished is not null
            ? await unfinished()
            : [.. (await scheduler.Library.Jobs.GetUnfinishedJobsAsync()).Select(job => (job.Id, job.Type))];

    private async Task<(Id<ProcessingJob> Id, string PackagePath)?> FindJobAsync(bool libraryOpened)
    {
        if (jobSystem?.Current is not { } scheduler)
        {
            return null;
        }

        if (libraryOpened && imports.Progress is null)
        {
            // Nothing reported yet, e.g. because processing is paused (MFC-1204). One left over from an earlier run of
            // the app can't run any more, so it isn't shown.
            return await UnfinishedMetadataImport.FindAsync(scheduler.Library, imports) is { } waiting ? (waiting.Job.Id, waiting.PackagePath) : null;
        }

        var found = (await UnfinishedAsync(scheduler)).Where(job => job.Type == PackageImportJobs.Job).ToList();
        return found.Count > 0 ? (found[0].Id, string.Empty) : null;
    }

    private bool EndWithOutcome()
    {
        if (imports.LastOutcome is not { } outcome || ReferenceEquals(outcome, before))
        {
            return false;
        }

        PackagePath = outcome.PackagePath;
        End(outcome.Succeeded ? ImportRunState.Done : ImportRunState.Failed, outcome);
        return true;
    }

    private void End(ImportRunState state, PackageImportOutcome? outcome)
    {
        Outcome = outcome;
        IsCancelling = false;
        State = state;
        RaiseChanged();

        // With the dialog open the result is only kept in the history (D1345).
        Notify();
    }

    private void Notify()
    {
        if (State == ImportRunState.Done && Outcome?.Result is { } result)
        {
            var review = result.NeedsReviewCount > 0 || result.ConflictCount > 0;
            notifications.Notify(new Notification(
                result.NeedsReviewCount > 0
                    ? localizer.Format(
                        "Import_Done_ToastReview",
                        localizer.Counted("Import_Done_Matched", result.MatchedCount),
                        localizer.Counted("Report_Summary_Review", result.NeedsReviewCount))
                    : localizer.Format("Import_Done_Toast", localizer.Counted("Import_Done_Matched", result.MatchedCount)),
                review ? NotificationSeverity.Warning : NotificationSeverity.Success,
                OpenReport is null ? null : new NotificationAction(localizer.Get("Import_OpenReport"), ImportMetadataCommands.OpenReportFromToast) { IsLasting = true },
                AlwaysShow: true,
                Sticky: review) { Kept = true, IsSeen = IsDialogOpen, Duration = this.clock.GetElapsedTime(startedAt) });
        }
        else if (State == ImportRunState.Failed)
        {
            notifications.Notify(new Notification(
                localizer.Get(Outcome?.Failure == PackageImportFailure.ReportNotStored ? "Import_ReportNotStored_Toast" : "Import_Failed_Toast"),
                NotificationSeverity.Error,
                new NotificationAction(localizer.Get("Import_Failed_Details"), ImportMetadataCommands.ShowDetails),
                Sticky: true) { IsSeen = IsDialogOpen });
        }
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't cancel the metadata import")]
    private static partial void LogCancelFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't look up the metadata import job")]
    private static partial void LogSyncFailed(ILogger logger, Exception exception);
}
