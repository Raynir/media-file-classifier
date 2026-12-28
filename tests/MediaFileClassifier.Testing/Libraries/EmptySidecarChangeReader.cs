using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

namespace MediaFileClassifier.Testing.Libraries;

/// <summary>
/// An edit history without changes, for library fakes.
/// </summary>
public sealed class EmptySidecarChangeReader : ISidecarChangeReader
{
    /// <inheritdoc />
    public Task<long> GetLatestPositionAsync(CancellationToken cancellationToken = default) => Task.FromResult(0L);

    /// <inheritdoc />
    public Task<SidecarChanges> ReadChangesAsync(Id<IndexedFolder> folderId, long after, int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SidecarChanges(new Dictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>(), after, IsLast: true, HasGap: false));

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>> ReadKeysAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, long after, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>>(new Dictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>());

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>> ReadUserKeysAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default) =>
        ReadKeysAsync(itemIds, 0, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<Id<MediaItem>>> ListSameNameItemsAsync(Id<MediaItem> itemId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Id<MediaItem>>>([]);

    /// <inheritdoc />
    public Task<long> GetResumePositionAsync(long after, long through, CancellationToken cancellationToken = default) => Task.FromResult(through);

    /// <inheritdoc />
    public Task<IReadOnlyList<Id<MediaItem>>> ListItemsAsync(Id<IndexedFolder> folderId, Id<MediaItem>? after, int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Id<MediaItem>>>([]);
}
