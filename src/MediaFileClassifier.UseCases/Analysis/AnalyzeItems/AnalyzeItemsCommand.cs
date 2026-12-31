using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediatR;

namespace MediaFileClassifier.UseCases.Analysis.AnalyzeItems;

/// <summary>
/// Queues an analysis job for items (E06-S01): one <c>analysis.item</c> work item per item, in the AI pool. The only
/// way analysis starts; automatic analysis of new items (E06-S07) sends it too.
/// </summary>
/// <param name="ItemIds">The items.</param>
/// <param name="Analyzers">Analyzer keys to run, e.g. only <c>ocr</c> to retry OCR; <c>null</c> for the whole profile.</param>
/// <param name="Description">The job's description, for progress; a default one if <c>null</c>.</param>
/// <param name="Priority">
/// The job's priority: <see cref="JobPriority.AiAnalysis"/> by default, <see cref="JobPriority.UserAction"/> when the
/// user waits for the result, e.g. "Analyze now" in "Find similar" (E09-S03-T03).
/// </param>
public sealed record AnalyzeItemsCommand(
    IReadOnlyCollection<Id<MediaItem>> ItemIds,
    IReadOnlyCollection<string>? Analyzers = null,
    string? Description = null,
    JobPriority Priority = JobPriority.AiAnalysis) : IRequest<Id<ProcessingJob>?>
{
    /// <summary>
    /// Gets the analyzers of single items, which replace <see cref="Analyzers"/> for them, e.g. only the outdated ones
    /// when re-indexing (E06-S07-T02). An item with an empty list is left out.
    /// </summary>
    public IReadOnlyDictionary<Id<MediaItem>, IReadOnlyList<string>>? ItemAnalyzers { get; init; }

    /// <summary>
    /// Gets a value indicating whether the describer and OCR results are staged for review instead of applied
    /// (E08-S06-T03): nothing changes until the user approves them.
    /// </summary>
    public bool Staged { get; init; }

    /// <summary>
    /// Gets a value indicating whether each item goes back to the review queue once analysed (Re-analyze from review,
    /// E08-S03-T03, D021), also when its results didn't change. Never combined with <see cref="Staged"/> (D642).
    /// </summary>
    public bool ReturnToReview { get; init; }

    /// <summary>
    /// Gets the most frames to read of single videos this time, e.g. of the long ones when the user chose fewer for them
    /// (D1386). It only ever lowers the setting's limit. Videos left out follow the setting.
    /// </summary>
    public IReadOnlyDictionary<Id<MediaItem>, int>? ItemMaxFrames { get; init; }

    /// <summary>
    /// Gets the scheduler to queue the job in, for a job, whose library may be closing; <see langword="null"/> for the
    /// open library's.
    /// </summary>
    public IJobScheduler? Scheduler { get; init; }
}
