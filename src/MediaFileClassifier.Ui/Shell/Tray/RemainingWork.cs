using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Maintenance;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Duplicates;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Models.DownloadModel;
using MediaFileClassifier.UseCases.Sidecars;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Ui.Shell.Tray;

/// <summary>
/// Tells whether anything runs that the automatic quit would cut off (E05-S07-T03). That's more than closing the window
/// asks about: downloads, maintenance and bulk actions count too. Jobs that can't go on by themselves, paused one by one
/// or waiting for a missing model, don't count (D1052).
/// </summary>
/// <param name="jobs">The job queue.</param>
/// <param name="batcher">Collects new items for automatic analysis, a moment before they are in the queue.</param>
/// <param name="work">Undos, bulk actions, merges and exports.</param>
/// <param name="backups">The running backup.</param>
/// <param name="restores">The running restore.</param>
/// <param name="maintenance">Library maintenance.</param>
/// <param name="downloads">The model downloads.</param>
/// <param name="updates">The download of an app update, and a restart that waits for the work to end.</param>
/// <param name="sidecars">Writes XMP sidecars.</param>
/// <param name="duplicates">Finds duplicates among new items.</param>
public sealed class RemainingWork(
    IJobSystem? jobs = null,
    AutoAnalyzeBatcher? batcher = null,
    LibraryWorkRegistry? work = null,
    LibraryBackupRunner? backups = null,
    RestoreActivity? restores = null,
    MaintenanceRunner? maintenance = null,
    ModelDownloadActivity? downloads = null,
    UpdateService? updates = null,
    SidecarSynchronizer? sidecars = null,
    DuplicateGroupMaintainer? duplicates = null)
{
    private bool IsDownloading => downloads is { Running: > 0 } || updates is { State: UpdateState.Downloading };

    private bool IsWritingInBackground => sidecars is { IsRunning: true } || duplicates is { IsRunning: true };

    // A restart that waits for the work brings the app back with the update, which quitting wouldn't.
    private bool IsAnythingRunning =>
        IsDownloading
        || IsWritingInBackground
        || updates is { IsWaitingForJobs: true }
        || maintenance?.Current is not null
        || work is { HasRunningWork: true }
        || backups is { State: BackupRunState.Running }
        || restores is { Finished.IsCompleted: false };

    /// <summary>
    /// Tells whether anything is left to do.
    /// </summary>
    /// <returns><see langword="true"/> if so.</returns>
    public async Task<bool> IsAnyLeftAsync()
    {
        if (IsAnythingRunning)
        {
            return true;
        }

        if (jobs?.Current is not { } scheduler)
        {
            return false;
        }

        // Before the queue is asked: a batch sent meanwhile is then in the queue.
        return batcher?.CountHeld(scheduler.Library) > 0 || await jobs.CountPendingAsync().ConfigureAwait(true) > 0

            // Something, such as an automatic backup, can begin while the queue is counted.
            || IsAnythingRunning;
    }

    /// <summary>
    /// Describes the work that neither the status bar's progress nor a backup, restore or undo tells.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <returns>The text, or <see langword="null"/> when there is none.</returns>
    public string? DescribeOther(Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        return maintenance?.Current is { } task ? MaintenanceStatusSegment.Describe(localizer, task, maintenance.Progress)
            : IsDownloading ? localizer["Tray_Downloading"]
            : IsWritingInBackground || work is { HasRunningWork: true } ? localizer["Tray_Working"]
            : null;
    }
}
