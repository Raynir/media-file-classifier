using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// The pairs of the open library: RAW files hidden behind their JPEG or HEIC (E03-S08-T06). Triggers queue the RAW files
/// whose pair may have changed when a file is imported, moved, renamed, goes missing, is excluded or comes back, so a pair
/// follows the files however they change. A changed pair raises <see cref="IMediaItemRepository.Changed"/>.
/// </summary>
public interface IItemPairRepository
{
    /// <summary>
    /// Reads the next queued RAW files and what their pair should be by <see cref="RawPairing"/>.
    /// </summary>
    /// <param name="limit">The most files to read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The files, also those whose pair stays as it is; empty when nothing is queued.</returns>
    Task<IReadOnlyList<ItemPairChange>> GetQueuedAsync(int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes changes read by <see cref="GetQueuedAsync"/> and takes their files off the queue. A file that changed again
    /// since stays queued and isn't written.
    /// </summary>
    /// <param name="changes">The changes.</param>
    /// <param name="now">The current time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The hidden items of the changes that were written.</returns>
    Task<IReadOnlySet<Id<MediaItem>>> ApplyAsync(IReadOnlyCollection<ItemPairChange> changes, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds which items are hidden behind a main item.
    /// </summary>
    /// <param name="itemIds">The items to check.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The hidden ones, each with its main item.</returns>
    Task<IReadOnlyDictionary<Id<MediaItem>, Id<MediaItem>>> GetMainItemsAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the items hidden behind main items.
    /// </summary>
    /// <param name="mainItemIds">The main items; others are ignored.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The pairs.</returns>
    Task<IReadOnlyList<ItemPair>> GetPairsAsync(IReadOnlyCollection<Id<MediaItem>> mainItemIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets whether any hidden file counts into the library's media size: one that is neither Missing nor Excluded.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Whether there is one.</returns>
    Task<bool> AnyCountedAsync(CancellationToken cancellationToken = default);
}
