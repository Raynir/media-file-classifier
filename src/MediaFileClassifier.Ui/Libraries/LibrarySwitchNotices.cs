using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.RecentLibraryList;
using MediatR;

namespace MediaFileClassifier.Ui.Libraries;

/// <summary>
/// What a library switch and the library list tell the user in toasts (E02-S08): the work that continues later, a metadata
/// and a library removed from the list. Holds what their buttons act on. Use it on the UI thread.
/// </summary>
/// <param name="sender">Sends the commands for the recent libraries.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="notifications">Shows the toasts.</param>
/// <param name="toasts">Takes toasts back that no longer apply.</param>
public sealed class LibrarySwitchNotices(
    ISender sender,
    Localizer localizer,
    INotificationService notifications,
    NotificationService toasts)
{
    private const string ContinuingKey = "library.continuing";
    private const string RemovedKey = "library.removed";

    private string? previousDirectory;
    private RemovedRecentLibrary? removed;

    /// <summary>
    /// Raised after the recent libraries changed through this class.
    /// </summary>
    public event EventHandler? ListChanged;

    /// <summary>Gets the folder of the library that was left with work to continue, or <see langword="null"/>.</summary>
    public string? PreviousDirectory => previousDirectory;

    /// <summary>
    /// Says what was opened: what continues in the library that was left.
    /// </summary>
    /// <param name="left">The library that was open before, or <see langword="null"/>.</param>
    public void Opened(LeftLibrary? left)
    {
        toasts.Dismiss(ContinuingKey);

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
}
