using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Maintenance;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Models.DownloadModel;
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
/// <param name="updates">The download of an app update.</param>
public sealed class RemainingWork(
    IJobSystem? jobs = null,
    AutoAnalyzeBatcher? batcher = null,
    LibraryWorkRegistry? work = null,
    LibraryBackupRunner? backups = null,
    RestoreActivity? restores = null,
    MaintenanceRunner? maintenance = null,
    ModelDownloadActivity? downloads = null,
    UpdateService? updates = null)
{
    private bool IsDownloading => downloads is { Running: > 0 } || updates is { State: UpdateState.Downloading };

    /// <summary>
    /// Tells whether anything is left to do.
    /// </summary>
    /// <returns><see langword="true"/> if so.</returns>
    public async Task<bool> IsAnyLeftAsync()
    {
        if (IsDownloading
            || maintenance?.Current is not null
            || work is { HasRunningWork: true }
            || backups is { State: BackupRunState.Running }
            || restores is { Finished.IsCompleted: false })
        {
            return true;
        }

        if (jobs?.Current is not { } scheduler)
        {
            return false;
        }

        // Before the queue is asked: a batch sent meanwhile is then in the queue.
        return batcher?.CountHeld(scheduler.Library) > 0 || await jobs.CountPendingAsync().ConfigureAwait(true) > 0;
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
            : work is { HasRunningWork: true } ? localizer["Tray_Working"]
            : null;
    }
}
