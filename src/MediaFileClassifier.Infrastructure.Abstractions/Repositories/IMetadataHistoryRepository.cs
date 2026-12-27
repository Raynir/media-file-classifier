using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;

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
