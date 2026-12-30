using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;

namespace MediaFileClassifier.Infrastructure.Abstractions.Notifications;

/// <summary>
/// Keeps the notification history outside the libraries (E15-S02-T01, D1346): one history per library ID and one for
/// the app, for which the ID is <see langword="null"/>. Another running copy of the app may use the same histories.
/// Problems with a file are logged and reported in the result, never thrown.
/// </summary>
public interface INotificationHistoryStore
{
    /// <summary>
    /// Reads a history, changes it and saves it, as one step that no other running copy can get in between.
    /// A damaged history is set aside and starts empty.
    /// </summary>
    /// <param name="library">The library, or <see langword="null"/> for the app.</param>
    /// <param name="change">Makes the new entries from the stored ones, newest first. It may run on any thread.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What is stored now.</returns>
    Task<StoredNotificationHistory> UpdateAsync(
        Id<Library>? library,
        Func<IReadOnlyList<StoredNotification>, IReadOnlyList<StoredNotification>> change,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the libraries that have a history.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Their IDs; empty when they can't be listed.</returns>
    Task<IReadOnlyList<Id<Library>>> ListLibrariesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a library's history.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when it was deleted, or couldn't be.</returns>
    Task DeleteAsync(Id<Library> library, CancellationToken cancellationToken = default);
}

/// <summary>
/// What <see cref="INotificationHistoryStore.UpdateAsync"/> left in the store.
/// </summary>
/// <param name="Entries">The stored entries, newest first, or <see langword="null"/> when they can't be read now.
/// Nothing was changed then.</param>
/// <param name="IsSaved">Whether the change is stored. When it isn't, <paramref name="Entries"/> are the ones before it.</param>
public sealed record StoredNotificationHistory(IReadOnlyList<StoredNotification>? Entries, bool IsSaved);
