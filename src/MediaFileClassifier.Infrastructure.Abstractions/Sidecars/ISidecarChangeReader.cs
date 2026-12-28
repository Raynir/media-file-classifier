using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

/// <summary>
/// Reads from the edit history which items need their sidecar updated (E07-S10-T03). The history is the queue: a
/// position in it survives a restart, and it names the tags and fields an item no longer has.
/// </summary>
public interface ISidecarChangeReader
{
    /// <summary>
    /// Gets the position after the newest change.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The ID of the newest change ever made, also when it was deleted since; 0 if there was none.</returns>
    Task<long> GetLatestPositionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the next changes of a folder's items.
    /// </summary>
    /// <param name="folderId">The folder.</param>
    /// <param name="after">The position to go on from.</param>
    /// <param name="limit">The highest number of changes to read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The changes.</returns>
    Task<SidecarChanges> ReadChangesAsync(Id<IndexedFolder> folderId, long after, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads which fields and tags of items changed.
    /// </summary>
    /// <param name="itemIds">The items.</param>
    /// <param name="after">The position to go on from.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The keys of the items that have changes.</returns>
    Task<IReadOnlyDictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>> ReadKeysAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, long after, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads which of the user's own fields and tags of items changed, over the whole history. Values that only an AI run
    /// or the file gave are left out.
    /// </summary>
    /// <param name="itemIds">The items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The keys of the items that have such changes.</returns>
    Task<IReadOnlyDictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>> ReadUserKeysAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the other files with an item's name, such as the JPEG of a RAW file. They may use the same sidecar, or
    /// become a pair with it.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items in the same directory whose path differs only in the extension.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> ListSameNameItemsAsync(Id<MediaItem> itemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the position that is safe to store. The history has one line for all the analyzers of an item's first
    /// analysis (and for its first import), so while that job isn't finished, later results come without a line of
    /// their own, and the item has to be looked at again after a restart.
    /// </summary>
    /// <param name="after">The stored position.</param>
    /// <param name="through">The position reached.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><paramref name="through"/>, or the position before the first such line.</returns>
    Task<long> GetResumePositionAsync(long after, long through, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists a folder's items in the order of their IDs, without excluded ones.
    /// </summary>
    /// <param name="folderId">The folder.</param>
    /// <param name="after">The last item of the previous page, or null for the first page.</param>
    /// <param name="limit">The page size.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The next items; empty at the end.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> ListItemsAsync(Id<IndexedFolder> folderId, Id<MediaItem>? after, int limit, CancellationToken cancellationToken = default);
}
