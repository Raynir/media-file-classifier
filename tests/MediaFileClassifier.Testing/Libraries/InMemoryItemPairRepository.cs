using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Testing.Libraries;

/// <summary>
/// <see cref="IItemPairRepository"/> that holds the pairs a test sets and never queues anything; the real queue is filled by
/// database triggers.
/// </summary>
public sealed class InMemoryItemPairRepository : IItemPairRepository
{
    /// <summary>
    /// Gets the pairs.
    /// </summary>
    public List<ItemPair> Pairs { get; } = [];

    /// <summary>
    /// Gets or sets what reading the queue waits for, for a test that stops an update half way.
    /// </summary>
    public Task Reading { get; set; } = Task.CompletedTask;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ItemPairChange>> GetQueuedAsync(int limit, CancellationToken cancellationToken = default)
    {
        await Reading.WaitAsync(cancellationToken).ConfigureAwait(false);
        return [];
    }

    /// <inheritdoc />
    public Task<IReadOnlySet<Id<MediaItem>>> ApplyAsync(IReadOnlyCollection<ItemPairChange> changes, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlySet<Id<MediaItem>>>(new HashSet<Id<MediaItem>>());

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Id<MediaItem>, Id<MediaItem>>> GetMainItemsAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<Id<MediaItem>, Id<MediaItem>>>(
            Pairs.Where(pair => itemIds.Contains(pair.ItemId)).ToDictionary(pair => pair.ItemId, pair => pair.MainItemId));

    /// <inheritdoc />
    public Task<IReadOnlyList<ItemPair>> GetPairsAsync(IReadOnlyCollection<Id<MediaItem>> mainItemIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ItemPair>>([.. Pairs.Where(pair => mainItemIds.Contains(pair.MainItemId))]);

    public Task<bool> AnyCountedAsync(CancellationToken cancellationToken = default) => Task.FromResult(Pairs.Count > 0);
}
