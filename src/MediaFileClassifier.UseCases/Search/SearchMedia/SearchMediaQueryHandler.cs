using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Search.SearchMedia;

/// <summary>
/// Runs <see cref="SearchMediaQuery"/> (E09-S01-T01): encodes the text with the text tower, then hands text and
/// vector to the search index, which runs the keyword and vector searches in parallel and fuses them. When the
/// semantic side can't run, the keyword results come back alone with the reason. A reference image (E09-S04) is
/// encoded with the image tower instead and searched by vector alone; when it can't be, there are no results.
/// </summary>
/// <param name="index">The search index.</param>
/// <param name="encoder">The query encoder.</param>
/// <param name="filters">The registered filters, for the request's <see cref="SearchMediaQuery.Filters"/>.</param>
/// <param name="operators">Maps the operators in the text (E09-S10) to filters and text conditions.</param>
/// <param name="logger">Logger.</param>
public sealed class SearchMediaQueryHandler(
    ISearchIndex index,
    SemanticQueryEncoder encoder,
    FilterRegistry filters,
    QueryMapper operators,
    ILogger<SearchMediaQueryHandler> logger) : IRequestHandler<SearchMediaQuery, MediaSearchResults>
{
    private readonly MediaSearchPlanner planner = new(encoder, filters, operators, logger);

    /// <inheritdoc />
    public async Task<MediaSearchResults> Handle(SearchMediaQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = await planner.PlanAsync(request, cancellationToken).ConfigureAwait(false);
        if (plan.Query is not { } query)
        {
            return new MediaSearchResults([], 0, [], SearchMode.Image, plan.Status);
        }

        var results = await index.SearchAsync(query, cancellationToken).ConfigureAwait(false);
        if (request.ReferenceImage is not null)
        {
            // Without a vector the index would list every item, which isn't an answer to "find this picture".
            return results.VectorSearchSkipped
                ? new MediaSearchResults([], 0, [], SearchMode.Image, SemanticSearchStatus.IndexNotReady)
                : new MediaSearchResults(results.Hits, results.TotalCount, [], SearchMode.Image, SemanticSearchStatus.Used, SkippedCount: results.SkippedCount) { LimitReached = results.LimitReached };
        }

        if (query.Text is null)
        {
            return new MediaSearchResults(results.Hits, results.TotalCount, [], SearchMode.Browse, SemanticSearchStatus.NotNeeded);
        }

        var status = results.VectorSearchSkipped ? SemanticSearchStatus.IndexNotReady : plan.Status;
        var mode = (status == SemanticSearchStatus.Used, results.Terms.Count > 0) switch
        {
            (true, true) => SearchMode.Hybrid,
            (true, false) => SearchMode.Semantic,
            _ => SearchMode.Keyword,
        };
        return new MediaSearchResults(results.Hits, results.TotalCount, results.Terms, mode, status, results.LessRelevantCount, results.SkippedCount) { LimitReached = results.LimitReached };
    }
}
