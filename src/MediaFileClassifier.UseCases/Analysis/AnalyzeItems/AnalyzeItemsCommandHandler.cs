using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.UseCases.Analysis.Pipeline;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Analysis.AnalyzeItems;

/// <summary>
/// Handles <see cref="AnalyzeItemsCommand"/>.
/// </summary>
/// <param name="jobs">Runs the jobs of the open library.</param>
/// <param name="logger">Logger.</param>
public sealed partial class AnalyzeItemsCommandHandler(IJobSystem jobs, ILogger<AnalyzeItemsCommandHandler> logger)
    : IRequestHandler<AnalyzeItemsCommand, Id<ProcessingJob>?>
{
    /// <inheritdoc />
    /// <returns>The job, or <c>null</c> when there's nothing to analyze or background processing isn't running.</returns>
    public async Task<Id<ProcessingJob>?> Handle(AnalyzeItemsCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.ItemIds);

        var perItem = request.ItemAnalyzers;
        var itemIds = request.ItemIds.Distinct()
            .Where(itemId => perItem is null
                ? true
                : perItem.TryGetValue(itemId, out var analyzers) ? analyzers.Count > 0 : request.Analyzers is not { Count: 0 })
            .ToList();
        if (itemIds.Count == 0 || (request.Analyzers is { Count: 0 } && perItem is null))
        {
            return null;
        }

        if ((request.Scheduler ?? jobs.Current) is not { } scheduler)
        {
            LogNotRunning(itemIds.Count);
            return null;
        }

        var payload = AnalysisPayload.Serialize(request.Analyzers, request.Staged, request.ReturnToReview);
        var work = itemIds.Select(itemId => new WorkItemRequest(
            AnalysisStages.Item,
            itemId,
            PayloadOf(itemId))).ToList();
        var description = request.Description ?? (itemIds.Count == 1 ? "Analyze 1 item" : $"Analyze {itemIds.Count} items");
        if (request.Staged)
        {
            description += AnalysisStages.StagedSuffix;
        }

        return await scheduler.EnqueueJobAsync(
            new JobRequest(AnalysisStages.AnalysisJob, description, request.Priority, work) { ItemIds = itemIds },
            cancellationToken).ConfigureAwait(false);

        // Most items share one payload; only those with analyzers or a frame limit of their own get another.
        string? PayloadOf(Id<MediaItem> itemId)
        {
            IReadOnlyList<string>? own = null;
            var hasOwn = perItem is not null && perItem.TryGetValue(itemId, out own);
            int? maxFrames = request.ItemMaxFrames is { } limits && limits.TryGetValue(itemId, out var limit) ? limit : null;
            return hasOwn || maxFrames is not null
                ? AnalysisPayload.Serialize(hasOwn ? own : request.Analyzers, request.Staged, request.ReturnToReview, maxFrames)
                : payload;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Background processing isn't running, so {Count} items aren't analyzed")]
    private partial void LogNotRunning(int count);
}
