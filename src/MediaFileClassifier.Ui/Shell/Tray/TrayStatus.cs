using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;

namespace MediaFileClassifier.Ui.Shell.Tray;

/// <summary>
/// Says what the app does while its window is hidden, for the tray icon (E05-S07). Between <see cref="Begin"/> and
/// <see cref="End"/> it also remembers what ended or failed.
/// </summary>
/// <param name="localizer">UI strings.</param>
/// <param name="processing">The status bar's progress, whose text the tray repeats.</param>
/// <param name="pause">Pauses and resumes processing.</param>
/// <param name="feed">The progress updates.</param>
/// <param name="progress">Tells when jobs finish, or <see langword="null"/> where there are none.</param>
/// <param name="session">The open library.</param>
/// <param name="notifications">Errors and warnings.</param>
/// <param name="backups">The running backup.</param>
/// <param name="restores">The running restore.</param>
/// <param name="work">The running undos.</param>
/// <param name="remaining">The other work, such as downloads.</param>
/// <param name="settings">The settings the menu shows.</param>
public sealed class TrayStatus(
    Localizer localizer,
    ProcessingStatusSegment processing,
    ProcessingPause pause,
    ProgressFeed feed,
    IJobProgress? progress = null,
    ILibrarySession? session = null,
    NotificationService? notifications = null,
    LibraryBackupRunner? backups = null,
    RestoreActivity? restores = null,
    LibraryWorkRegistry? work = null,
    RemainingWork? remaining = null,
    ISettingsStore? settings = null)
{
    // The system's limit is 128 characters with the closing zero.
    internal const int MaxToolTipLength = 127;

    private long failedItems;
    private volatile bool needsAttention;
    private volatile bool hadWork;
    private bool active;

    /// <summary>
    /// Starts remembering what ends or fails, when the window hides.
    /// </summary>
    public void Begin()
    {
        if (active)
        {
            return;
        }

        active = true;
        hadWork = false;
        needsAttention = false;
        Interlocked.Exchange(ref failedItems, 0);
        if (progress is not null)
        {
            progress.JobFinished += OnJobFinished;
        }

        if (notifications is not null)
        {
            notifications.Raised += OnNotification;
        }
    }

    /// <summary>
    /// Forgets it again, when the window is back.
    /// </summary>
    public void End()
    {
        if (!active)
        {
            return;
        }

        active = false;
        if (progress is not null)
        {
            progress.JobFinished -= OnJobFinished;
        }

        if (notifications is not null)
        {
            notifications.Raised -= OnNotification;
        }
    }

    /// <summary>
    /// Reads what the icon shows now.
    /// </summary>
    /// <returns>The content.</returns>
    public TrayContent Read()
    {
        var (badge, status) = Describe();
        if (badge != TrayBadge.None)
        {
            hadWork = true;
        }

        var title = localizer["App_Title"];
        return new TrayContent(
            needsAttention ? TrayBadge.Attention : badge,
            title + "\n" + Cut(status, MaxToolTipLength - title.Length - 1),
            session?.Current?.Library.Name,
            status,
            localizer["Tray_Open"],
            localizer[pause.IsAnythingPaused ? "Processing_ResumeAll" : "Processing_PauseAll"],
            pause.IsAnythingPaused || feed.Current.ActiveJobCount > 0,
            localizer["Tray_Quit"],
            settings is not null && HiddenWork.Applies(settings.Get(KnownSettings.CloseWindow)) ? localizer["Tray_QuitWhenDone"] : null,
            settings?.Get(KnownSettings.QuitWhenDone) == true);
    }

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 1)].TrimEnd() + "…";

    private (TrayBadge Badge, string Status) Describe()
    {
        if (restores is { Finished.IsCompleted: false })
        {
            return (TrayBadge.Working, localizer["QuitRestore_Reason"]);
        }

        if (work is { HasRunningUndo: true })
        {
            return (TrayBadge.Working, localizer["QuitUndo_Reason"]);
        }

        // Paused or waiting work comes after a backup, which goes on.
        var standsStill = pause.IsPaused || processing.IsWaiting;
        if (processing.Text is { } text && !standsStill)
        {
            return (TrayBadge.Working, text);
        }

        if (backups is { State: BackupRunState.Running })
        {
            return (TrayBadge.Working, localizer["Tray_BackingUp"]);
        }

        if (remaining?.DescribeOther(localizer) is { } other)
        {
            return (TrayBadge.Working, other);
        }

        if (pause.IsPaused)
        {
            // The status bar says it a moment later.
            return (TrayBadge.Paused, localizer["Processing_PausedStatus"]);
        }

        if (processing.Text is { } waiting)
        {
            return (TrayBadge.Paused, waiting);
        }

        return (TrayBadge.None, (Interlocked.Read(ref failedItems), hadWork) switch
        {
            (0, true) => localizer["Tray_Done"],
            (0, false) => localizer["Tray_Ready"],
            (1, _) => localizer["Tray_DoneFailedOne"],
            (var failed, _) => localizer.Format("Tray_DoneFailed", Format.Number(failed)),
        });
    }

    // Both can come on any thread; the window reads them the next time it refreshes the icon.
    private void OnJobFinished(object? sender, JobFinishedEventArgs e)
    {
        hadWork = true;

        // An item can fail in several stages, and counts once, as in the notification.
        var items = e.Progress.Stages.Where(stage => !stage.IsWholeTarget).Select(stage => stage.Total).DefaultIfEmpty(e.Progress.Failed).Max();
        Interlocked.Add(ref failedItems, Math.Min(items, e.Progress.Failed));
    }

    private void OnNotification(object? sender, Notification notification)
    {
        if (notification.Severity is NotificationSeverity.Warning or NotificationSeverity.Error)
        {
            needsAttention = true;
        }
    }
}
