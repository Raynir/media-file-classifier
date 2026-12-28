using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.History;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// The library's edit history (E07-S07). It's written by the metadata write paths themselves, each in the transaction
/// of its change; this reads it and undoes operations from it.
/// </summary>
public interface IMetadataHistoryRepository
{
    /// <summary>
    /// Reads a logged operation.
    /// </summary>
    /// <param name="operationId">The operation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entry, or <see langword="null"/> if it changed nothing or was pruned.</returns>
    Task<MetadataLogOperation?> GetOperationAsync(Id<MetadataOperation> operationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the logged operations of some kinds, newest first.
    /// </summary>
    /// <param name="kinds">The kinds.</param>
    /// <param name="offset">The number of entries to skip.</param>
    /// <param name="limit">The most entries to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entries.</returns>
    Task<IReadOnlyList<MetadataLogOperation>> GetOperationsAsync(
        IReadOnlyCollection<MetadataOperationKind> kinds,
        int offset,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads a page of an item's history, newest first, one entry per operation.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="before">The <see cref="ItemHistoryPage.Next"/> of the page before, or <see langword="null"/> for the first page.</param>
    /// <param name="limit">The most entries to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page; empty for an item without a history.</returns>
    Task<ItemHistoryPage> GetItemHistoryAsync(Id<MediaItem> itemId, long? before, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Works out what <see cref="RestoreAsync"/> would do now, without changing anything.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="operationId">The operation whose change of the item is taken back.</param>
    /// <param name="target">Which values.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The preview, or <see langword="null"/> if the item has no such entry, for example because it was pruned.</returns>
    Task<HistoryRestorePreview?> PreviewRestoreAsync(
        Id<MediaItem> itemId,
        Id<MetadataOperation> operationId,
        HistoryRestoreTarget target,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts values of an item back to what they were before a change, also if they were changed again since (D1167).
    /// The restore is an operation of its own, which <see cref="UndoAsync"/> undoes. Values that can't be restored are
    /// left out.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="operationId">The operation whose change of the item is taken back.</param>
    /// <param name="target">Which values.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was written, without keys if nothing had to change; <see langword="null"/> if the item has no such entry.</returns>
    Task<HistoryRestoreResult?> RestoreAsync(
        Id<MediaItem> itemId,
        Id<MetadataOperation> operationId,
        HistoryRestoreTarget target,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts what <see cref="UndoAsync"/> would put back now and what it would skip, without changing anything.
    /// </summary>
    /// <param name="operationId">The operation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The counts; empty if the operation isn't in the history or is undone already.</returns>
    Task<MetadataUndoCounts> PreviewUndoAsync(Id<MetadataOperation> operationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Undoes a logged operation, also after a restart, in batches that are each one transaction. Only what is still as
    /// the operation left it goes back (D1172). A tag operation puts an item's tags back together or not at all. The
    /// undo is an operation of its own. After a cancelled or failed undo, a second call goes on where it stopped.
    /// </summary>
    /// <param name="operationId">The operation.</param>
    /// <param name="written">Called after each batch commits, with the items put back.</param>
    /// <param name="progress">Receives the number of items handled so far.</param>
    /// <param name="cancellationToken">Cancellation token. Batches already written stay written.</param>
    /// <returns>The counts of this call; empty if the operation isn't in the history or is undone already.</returns>
    /// <exception cref="NotSupportedException">The operation changed values this version can't put back.</exception>
    Task<MetadataUndoCounts> UndoAsync(
        Id<MetadataOperation> operationId,
        Action<IReadOnlyList<Id<MediaItem>>>? written = null,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the changes <see cref="PruneAsync"/> would delete now.
    /// </summary>
    /// <param name="cutoff">The time, or <see langword="null"/> for the whole history.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of changed values.</returns>
    Task<int> CountPrunableAsync(DateTimeOffset? cutoff, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes whole operations whose last change is before a time (D1170), with the tag operations and deleted custom
    /// fields that only they could bring back. An operation stays as long as one that started before its end stays, so
    /// what is kept has no gaps. Running tag operations and undos stay. One short transaction takes the operations out
    /// of the history; their rows are deleted in small batches, and a stopped deletion goes on with the next call.
    /// </summary>
    /// <param name="cutoff">The time, or <see langword="null"/> to clear the history: everything but what is running.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of changed values deleted.</returns>
    Task<int> PruneAsync(DateTimeOffset? cutoff, CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears the history as <see cref="PruneAsync"/> does without a time, and lets it start now. Both happen in one
    /// transaction, so a clearing that is stopped before it changes nothing.
    /// </summary>
    /// <param name="library">The open library's record, which gets the new date once it's stored.</param>
    /// <param name="now">Current time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of changed values deleted.</returns>
    Task<int> ClearAsync(Library library, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Works out the space the history takes in the library file, to about a tenth. It reads the whole history.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The size in bytes.</returns>
    Task<long> GetSizeAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// What an undo from the history puts back and what it skips.
/// </summary>
/// <param name="RestoredItems">Items with a value put back.</param>
/// <param name="SkippedItems">Items with a value that was changed since and stays. An item can be in both counts.</param>
/// <param name="SkippedValues">Fields and tags that were changed since and stay.</param>
public sealed record MetadataUndoCounts(int RestoredItems, int SkippedItems, int SkippedValues)
{
    /// <summary>
    /// Gets the counts of nothing.
    /// </summary>
    public static MetadataUndoCounts None { get; } = new(0, 0, 0);
}
