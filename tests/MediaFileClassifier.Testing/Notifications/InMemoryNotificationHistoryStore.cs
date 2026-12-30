using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;

namespace MediaFileClassifier.Testing.Notifications;

/// <summary>
/// Notification histories kept in memory.
/// </summary>
public sealed class InMemoryNotificationHistoryStore : INotificationHistoryStore
{
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, IReadOnlyList<StoredNotification>> histories = [];

    /// <inheritdoc />
    public Task<StoredNotificationHistory> UpdateAsync(
        Id<Library>? library,
        Func<IReadOnlyList<StoredNotification>, IReadOnlyList<StoredNotification>> change,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (gate)
        {
            var key = library?.Value ?? Guid.Empty;
            return Task.FromResult(new StoredNotificationHistory(histories[key] = change(histories.GetValueOrDefault(key) ?? []), IsSaved: true));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Id<Library>>> ListLibrariesAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            return Task.FromResult<IReadOnlyList<Id<Library>>>([.. histories.Keys.Where(key => key != Guid.Empty).Select(key => new Id<Library>(key))]);
        }
    }

    /// <inheritdoc />
    public Task DeleteAsync(Id<Library> library, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            histories.Remove(library.Value);
            return Task.CompletedTask;
        }
    }
}
