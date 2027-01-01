using MediaFileClassifier.UseCases.Analysis.Pipeline;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediaFileClassifier.UseCases.Analysis.Keyframes;
using MediatR;

namespace MediaFileClassifier.UseCases.Analysis.AnalyzeScope;

/// <summary>
/// Handles <see cref="AnalyzeScopeCommand"/>: resolves the scope and queues it through <see cref="AnalyzeItemsCommand"/>,
/// so the count of a <see cref="ResolveAnalysisScopeQuery"/> is the count queued.
/// </summary>
/// <param name="sender">Sends the query and the job command.</param>
public sealed class AnalyzeScopeCommandHandler(ISender sender) : IRequestHandler<AnalyzeScopeCommand, AnalyzeScopeResult>
{
    private const string OutdatedPrefix = "Re-index ";
    private const string OutdatedSuffix = " outdated items";

    /// <inheritdoc />
    public async Task<AnalyzeScopeResult> Handle(AnalyzeScopeCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var items = await sender.Send(new ResolveAnalysisScopeQuery(request.Scope, request.Analyzers), cancellationToken).ConfigureAwait(false);
        if (items.Count == 0)
        {
            return new AnalyzeScopeResult(null, 0);
        }

        var description = request.Description ?? Describe(request.Scope, items.Count);
        var command = new AnalyzeItemsCommand(items.ItemIds, request.Analyzers, description)
        {
            ItemAnalyzers = request.ItemAnalyzers ?? items.ItemAnalyzers,
            Staged = request.Staged,
            ItemMaxFrames = request.ReduceLongVideos ? items.LongVideos.ToDictionary(video => video.ItemId, _ => VideoFrameLimit.ReducedFrames) : null,
        };
        var jobId = await sender.Send(command, cancellationToken).ConfigureAwait(false);
        return new AnalyzeScopeResult(jobId, items.Count);
    }

    /// <summary>
    /// Names the job of a scope for the processing panel.
    /// </summary>
    /// <param name="scope">The scope.</param>
    /// <param name="count">How many items it covers.</param>
    /// <returns>The description, or <see langword="null"/> to let the job command describe it.</returns>
    public static string? Describe(AnalysisScope scope, int count) => scope switch
    {
        AnalysisScope.PendingScope => $"Analyze {count} pending items",
        AnalysisScope.SearchResultsScope => $"Analyze {count} search results",
        AnalysisScope.FolderScope => $"Analyze {count} items in a folder",
        AnalysisScope.OutdatedScope => $"{OutdatedPrefix}{count}{OutdatedSuffix}",
        AnalysisScope.LibraryScope => $"Re-index all {count} items",
        _ => null,
    };

    /// <summary>
    /// Tells whether a job is a re-analysis of outdated items, by the description <see cref="Describe"/> gave it.
    /// </summary>
    /// <param name="description">The job's description.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsOutdatedJob(string description)
    {
        ArgumentNullException.ThrowIfNull(description);

        var unstaged = AnalysisStages.IsStaged(description) ? description[..^AnalysisStages.StagedSuffix.Length] : description;
        return unstaged.StartsWith(OutdatedPrefix, StringComparison.Ordinal) && unstaged.EndsWith(OutdatedSuffix, StringComparison.Ordinal);
    }
}
