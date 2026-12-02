namespace MediaFileClassifier.Infrastructure.Abstractions.Review;

/// <summary>
/// Reads the review queue (E08-S01, D021): the items whose AI results the user hasn't reviewed yet.
/// </summary>
/// <remarks>
/// <para>
/// An item is queued when it is <c>Indexed</c>, <c>Unreviewed</c>, and has AI results to review: at least one active,
/// completed analysis run that isn't rejected. Items without AI results (analysis off or skipped, embeddings only) are
/// never queued (user choice, MFC-635). An item leaves the queue when it is reviewed, and comes back when a new run
/// changes its effective values (E08-S01-T03).
/// </para>
/// <para>
/// Paging is by keyset: pass the last <see cref="ReviewQueuePosition"/> as <c>after</c>. Reads see the committed state
/// at the time of the call, so an item reviewed meanwhile simply isn't returned again. The next item takes well under
/// 20 ms at 100,000 items (<c>ReviewQueueBenchmarkTests</c>).
/// </para>
/// </remarks>
public interface IReviewQueue
{
    /// <summary>
    /// Gets the first queued item after a position, e.g. the next item after Skip (D021).
    /// </summary>
    /// <param name="scope">Which items to cover.</param>
    /// <param name="order">The queue order.</param>
    /// <param name="after">The position to start after, or <c>null</c> for the start of the queue. When the result is
    /// <c>null</c> but the queue isn't empty, the caller can start over from the beginning.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The next item's position, or <c>null</c> if none follows.</returns>
    Task<ReviewQueuePosition?> GetNextAsync(
        ReviewQueueScope scope,
        ReviewQueueOrder order = ReviewQueueOrder.NewestImportFirst,
        ReviewQueuePosition? after = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a page of queued items in queue order.
    /// </summary>
    /// <param name="scope">Which items to cover.</param>
    /// <param name="order">The queue order.</param>
    /// <param name="after">The last position of the previous page, or <c>null</c> for the first page.</param>
    /// <param name="limit">The page size, from 1 to 1000.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The positions, in queue order.</returns>
    Task<IReadOnlyList<ReviewQueuePosition>> GetPageAsync(
        ReviewQueueScope scope,
        ReviewQueueOrder order,
        ReviewQueuePosition? after,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the reviewed and the queued items of a scope, for the Pending review count and the progress display.
    /// </summary>
    /// <param name="scope">Which items to cover.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The counts.</returns>
    Task<ReviewProgress> GetProgressAsync(ReviewQueueScope scope, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tells whether any AI value or tag of the library has a confidence, so the Review page offers
    /// <see cref="ReviewQueueOrder.LowestConfidenceFirst"/> only then (D638).
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns><c>true</c> if at least one AI result has a confidence.</returns>
    Task<bool> HasConfidenceAsync(CancellationToken cancellationToken = default);
}
