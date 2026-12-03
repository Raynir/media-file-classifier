using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediatR;

namespace MediaFileClassifier.UseCases.Review.ReanalyzeItems;

/// <summary>
/// The review action Re-analyze (E08-S03-T03, D021): queues a whole-profile analysis of the items with user priority.
/// Nothing changes until a run lands; then the item returns to the review queue with the new results, also when they
/// equal the old ones. Never staged (D642).
/// </summary>
/// <param name="ItemIds">The items. Items that don't exist or can't be analysed are skipped by the job.</param>
public sealed record ReanalyzeItemsCommand(IReadOnlyCollection<Id<MediaItem>> ItemIds) : IRequest<ReanalyzeItemsResult>;

/// <summary>
/// What <see cref="ReanalyzeItemsCommand"/> queued.
/// </summary>
/// <param name="JobId">The analysis job, or <see langword="null"/> when nothing was queued (no items, or background
/// processing isn't running).</param>
/// <param name="ItemIds">The items queued.</param>
public sealed record ReanalyzeItemsResult(Id<ProcessingJob>? JobId, IReadOnlyList<Id<MediaItem>> ItemIds);

/// <summary>
/// Handles <see cref="ReanalyzeItemsCommand"/>.
/// </summary>
/// <param name="sender">Sends the analysis command.</param>
public sealed class ReanalyzeItemsCommandHandler(ISender sender) : IRequestHandler<ReanalyzeItemsCommand, ReanalyzeItemsResult>
{
    /// <inheritdoc />
    public async Task<ReanalyzeItemsResult> Handle(ReanalyzeItemsCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.ItemIds);

        var itemIds = request.ItemIds.Distinct().ToList();
        if (itemIds.Count == 0)
        {
            return new ReanalyzeItemsResult(null, []);
        }

        var description = itemIds.Count == 1 ? "Re-analyze 1 item for review" : $"Re-analyze {itemIds.Count} items for review";
        var jobId = await sender.Send(
            new AnalyzeItemsCommand(itemIds, Description: description, Priority: JobPriority.UserAction) { ReturnToReview = true },
            cancellationToken).ConfigureAwait(false);
        return new ReanalyzeItemsResult(jobId, jobId is null ? [] : itemIds);
    }
}
