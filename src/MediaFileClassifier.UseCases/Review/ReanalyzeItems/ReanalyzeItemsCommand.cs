using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediaFileClassifier.UseCases.Analysis.Keyframes;
using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.UseCases.Activity.RecordActivity;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using MediatR;

namespace MediaFileClassifier.UseCases.Review.ReanalyzeItems;

/// <summary>
/// The review action Re-analyze (E08-S03-T03, D021): queues a whole-profile analysis of the items with user priority.
/// Nothing changes until a run lands; then the item returns to the review queue with the new results, also when they
/// equal the old ones. Never staged (D642). The action goes on the review undo stack, whose undo cancels the job
/// (E08-S03-T04), and into the activity log.
/// </summary>
/// <param name="ItemIds">The items. Items that don't exist or can't be analysed are skipped by the job.</param>
public sealed record ReanalyzeItemsCommand(IReadOnlyCollection<Id<MediaItem>> ItemIds) : IRequest<ReanalyzeItemsResult>
{
    /// <summary>
    /// Gets a value indicating whether to read at most 16 frames of the long videos this time (D1386).
    /// </summary>
    public bool ReduceLongVideos { get; init; }
}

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
/// <param name="sender">Sends the analysis command and records the activity.</param>
/// <param name="undo">Keeps the action for its undo, or <see langword="null"/> for none.</param>
/// <param name="jobs">The jobs of the open library, which the activity is recorded in too.</param>
public sealed class ReanalyzeItemsCommandHandler(ISender sender, ReviewUndoStack? undo = null, IJobSystem? jobs = null) : IRequestHandler<ReanalyzeItemsCommand, ReanalyzeItemsResult>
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

        // Kept, because the library may be replaced while the job is stored.
        var scheduler = jobs?.Current;
        var description = itemIds.Count == 1 ? "Re-analyze 1 item for review" : $"Re-analyze {itemIds.Count} items for review";
        Dictionary<Id<MediaItem>, int>? maxFrames = null;
        if (request.ReduceLongVideos)
        {
            var scope = await sender.Send(new ResolveAnalysisScopeQuery(AnalysisScope.Items(itemIds)), cancellationToken).ConfigureAwait(false);
            maxFrames = scope.LongVideos.ToDictionary(video => video.ItemId, _ => VideoFrameLimit.ReducedFrames);
        }

        var jobId = await sender.Send(
            new AnalyzeItemsCommand(itemIds, Description: description, Priority: JobPriority.UserAction)
            {
                ReturnToReview = true,
                Scheduler = scheduler,
                ItemMaxFrames = maxFrames,
            },
            cancellationToken).ConfigureAwait(false);
        if (jobId is null)
        {
            return new ReanalyzeItemsResult(null, []);
        }

        undo?.Push(new ReviewUndoEntry(ReviewUndoAction.Reanalyze, itemIds) { JobId = jobId });
        await sender.Send(
            new RecordActivityCommand(
                ActivityEventType.Review,
                Counts: new Dictionary<string, long> { [ActivityCounts.Reanalyzed] = itemIds.Count },
                ItemId: itemIds.Count == 1 ? itemIds[0] : null) { Library = scheduler?.Library },
            CancellationToken.None).ConfigureAwait(false);
        return new ReanalyzeItemsResult(jobId, itemIds);
    }
}
