using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.RecentLibraryList;
using MediaFileClassifier.UseCases.LibraryPackages.WaitingImport;
using MediatR;

namespace MediaFileClassifier.Ui.Libraries;

/// <summary>
/// What a library switch and the library list tell the user in toasts (E02-S08): the work that continues later, a metadata
/// import that waits (MFC-1204) and a library removed from the list. Holds what their buttons act on. Use it on the UI thread.
/// </summary>
/// <param name="sender">Sends the commands for the recent libraries.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="notifications">Shows the toasts.</param>
/// <param name="toasts">Takes toasts back that no longer apply.</param>
/// <param name="jobs">The open library's jobs, or <see langword="null"/> for none.</param>
/// <param name="session">Tells when the open library goes, which takes its toast with it.</param>
public sealed class LibrarySwitchNotices(
    ISender sender,
    Localizer localizer,
    INotificationService notifications,
    NotificationService toasts,
    IJobSystem? jobs = null,
    ILibrarySession? session = null)
{
    private const string ContinuingKey = "library.continuing";
    private const string WaitingKey = "library.waiting-import";
    private const string RemovedKey = "library.removed";

    private string? previousDirectory;
    private RemovedRecentLibrary? removed;
    private WaitingMetadataImport? waiting;
    private IJobScheduler? watched;

    /// <summary>
    /// Raised after the recent libraries changed through this class.
    /// </summary>
    public event EventHandler? ListChanged;

    /// <summary>Gets the folder of the library that was left with work to continue, or <see langword="null"/>.</summary>
    public string? PreviousDirectory => previousDirectory;

    /// <summary>
    /// Says what was opened: what continues in the library that was left, and the import that waits in the new one.
    /// </summary>
    /// <param name="left">The library that was open before, or <see langword="null"/>.</param>
    /// <param name="import">The metadata import that waits, or <see langword="null"/>.</param>
    public void Opened(LeftLibrary? left, WaitingMetadataImport? import)
    {
        toasts.Dismiss(ContinuingKey);
        ForgetWaiting();

        if (left is { ContinuingItems: > 0 })
        {
            previousDirectory = left.LibraryDirectory;
            var message = left.ContinuingItems == 1
                ? localizer.Format("LibrarySwitch_Continues_One", left.Name)
                : localizer.Format("LibrarySwitch_Continues_Other", Format.Number(left.ContinuingItems), left.Name);

            // Shown even when informational toasts are off: it has the way back.
            notifications.Notify(new Notification(
                message,
                Action: new NotificationAction(localizer.Get("LibrarySwitch_SwitchBack"), LibrarySwitcherCommands.SwitchBack),
                Key: ContinuingKey,
                AlwaysShow: true));
        }

        if (import is null)
        {
            return;
        }

        waiting = import;
        watched = jobs?.Current;
        if (session is not null)
        {
            session.CurrentChanged -= OnCurrentChanged;
            session.CurrentChanged += OnCurrentChanged;
        }

        if (watched is not null)
        {
            watched.PauseChanged += OnPauseChanged;
        }

        notifications.Notify(new Notification(
            localizer.Get("LibrarySwitch_ImportWaiting"),
            NotificationSeverity.Warning,
            new NotificationAction(localizer.Get("LibrarySwitch_Resume"), LibrarySwitcherCommands.ResumeImport),
            WaitingKey,
            Sticky: true));
    }

    /// <summary>
    /// Lets the waiting import run: whatever pauses it is resumed.
    /// </summary>
    /// <returns>A task that completes once it's resumed.</returns>
    public async Task ResumeImportAsync()
    {
        if (waiting is not { } import || jobs?.Current is not { } scheduler || !ReferenceEquals(scheduler, watched))
        {
            return;
        }

        ForgetWaiting();
        scheduler.Resume();
        if (scheduler.IsPoolPaused(ResourcePool.Io))
        {
            scheduler.ResumePool(ResourcePool.Io);
        }

        if (import.IsJobPaused)
        {
            await scheduler.ResumeJobAsync(import.JobId);
        }
    }

    /// <summary>
    /// Takes a library off the list and offers Undo. Its files stay.
    /// </summary>
    /// <param name="libraryDirectory">The library folder.</param>
    /// <returns>A task that completes once it's removed.</returns>
    public async Task RemoveAsync(string libraryDirectory)
    {
        if (await sender.Send(new RemoveRecentLibraryCommand(libraryDirectory)) is not { } taken)
        {
            return;
        }

        removed = taken;
        notifications.Info(
            localizer.Format("Switcher_Removed", taken.Library.Name),
            new NotificationAction(localizer.Get("Switcher_Undo"), LibrarySwitcherCommands.UndoRemove));
        ListChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Puts the library removed last back in its place.
    /// </summary>
    /// <returns>A task that completes once it's back.</returns>
    public async Task UndoRemoveAsync()
    {
        if (removed is not { } library)
        {
            return;
        }

        removed = null;
        toasts.Dismiss(RemovedKey);
        await sender.Send(new RestoreRecentLibraryCommand(library));
        ListChanged?.Invoke(this, EventArgs.Empty);
    }

    // Resumed some other way, e.g. from the processing panel: the toast would be wrong.
    private void OnPauseChanged(object? sender, EventArgs e) => UiDispatch.Post(() => _ = CheckStillWaitingAsync());

    // Asked again: the job itself may have been resumed, which the answer at opening time can't say.
    private async Task CheckStillWaitingAsync()
    {
        if (waiting is not { } import)
        {
            return;
        }

        var still = await sender.Send(new GetWaitingMetadataImportQuery());
        if (!ReferenceEquals(waiting, import))
        {
            return;
        }

        if (still is null)
        {
            ForgetWaiting();
        }
        else
        {
            waiting = still;
        }
    }

    // The open library was deleted or replaced: its import can't be resumed from here.
    private void OnCurrentChanged(object? sender, EventArgs e) => UiDispatch.Post(() =>
    {
        if (watched is not null && !ReferenceEquals(jobs?.Current, watched))
        {
            ForgetWaiting();
        }
    });

    private void ForgetWaiting()
    {
        if (watched is not null)
        {
            watched.PauseChanged -= OnPauseChanged;
            watched = null;
        }

        waiting = null;
        toasts.Dismiss(WaitingKey);
    }
}
