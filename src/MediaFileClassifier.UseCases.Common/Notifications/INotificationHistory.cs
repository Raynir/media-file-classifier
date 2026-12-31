using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;

namespace MediaFileClassifier.UseCases.Common.Notifications;

/// <summary>
/// The kept notifications of the open library and of the app (E15-S02, D1345–D1348). Every member can be called from any
/// thread and none waits for the disk: a change shows at once and is saved in the background.
/// </summary>
public interface INotificationHistory
{
    /// <summary>
    /// Raised on any thread after <see cref="Entries"/> or <see cref="UnreadCount"/> may have changed.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Gets the entries of the open library and of the app, newest first. A library's saved entries appear a moment
    /// after it opened, with <see cref="Changed"/>.
    /// </summary>
    IReadOnlyList<NotificationEntry> Entries { get; }

    /// <summary>
    /// Gets how many of <see cref="Entries"/> are unread.
    /// </summary>
    int UnreadCount { get; }

    /// <summary>
    /// Adds a notification as an unread entry. An entry with the same key goes.
    /// </summary>
    /// <param name="notification">The notification.</param>
    /// <returns>The notification with <see cref="Notification.Entry"/> set.</returns>
    Notification Add(Notification notification);

    /// <summary>
    /// Finds an entry by its ID, also one of a library that isn't open.
    /// </summary>
    /// <param name="id">The entry's ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entry, or <see langword="null"/> when it is gone.</returns>
    Task<NotificationEntry?> FindAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks an entry as read.
    /// </summary>
    /// <param name="id">The entry's ID.</param>
    /// <param name="library">Its library, when that may not have been open in this run, or <see langword="null"/>.</param>
    void MarkRead(Guid id, NotificationLibrary? library = null);

    /// <summary>
    /// Marks all <see cref="Entries"/> as read.
    /// </summary>
    void MarkAllRead();

    /// <summary>
    /// Removes an entry.
    /// </summary>
    /// <param name="id">The entry's ID.</param>
    /// <returns>What was removed, for <see cref="Restore"/>.</returns>
    RemovedNotifications Remove(Guid id);

    /// <summary>
    /// Removes all <see cref="Entries"/>.
    /// </summary>
    /// <returns>What was removed, for <see cref="Restore"/>.</returns>
    RemovedNotifications Clear();

    /// <summary>
    /// Puts removed entries back in their place. One whose key a newer entry has stays away.
    /// </summary>
    /// <param name="removed">What was removed.</param>
    void Restore(RemovedNotifications removed);

    /// <summary>
    /// Takes back the buttons that no longer apply from the entries with a key. The entries stay, and so do their
    /// lasting buttons, which open the current state.
    /// </summary>
    /// <param name="key">The key.</param>
    void Withdraw(string key);

    /// <summary>
    /// Reads the shown histories again, for what another running copy of the app changed. Call it when the entries
    /// come on screen.
    /// </summary>
    /// <returns>A task that completes when they were read, or couldn't be.</returns>
    Task RefreshAsync();

    /// <summary>
    /// Deletes the history of a deleted library.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <returns>A task that completes when it was deleted, or couldn't be.</returns>
    Task ForgetLibraryAsync(Id<Library> library);
}

/// <summary>
/// Entries taken out of the history, which <see cref="INotificationHistory.Restore"/> can put back while the app runs.
/// </summary>
public sealed class RemovedNotifications
{
    internal RemovedNotifications(IReadOnlyList<NotificationHistory.Removed> entries) => Entries = entries;

    /// <summary>
    /// Gets how many entries were removed.
    /// </summary>
    public int Count => Entries.Count;

    internal IReadOnlyList<NotificationHistory.Removed> Entries { get; }
}
