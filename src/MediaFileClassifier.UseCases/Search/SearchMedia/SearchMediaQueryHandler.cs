using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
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
    /// <inheritdoc />
    public async Task<MediaSearchResults> Handle(SearchMediaQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ReferenceImage is { } image)
        {
            return await SearchByImageAsync(request, image, request.Filters.ApplyTo(request.Filter, filters), cancellationToken).ConfigureAwait(false);
        }

        // Operators in the text (E09-S10) set filters, replacing the panel's value for the same filter, and add
        // conditions on the indexed text; the words left are searched as before.
        var query = await operators.MapAsync(QueryParser.Parse(SearchText.Normalise(request.Text)), cancellationToken).ConfigureAwait(false);
        var filter = query.ApplyTo(query.ApplyTo(request.Filters).ApplyTo(request.Filter, filters));
        var text = query.Text;
        if (text.Length == 0)
        {
            var listed = await index.SearchAsync(
                new SearchQuery
                {
                    Filter = filter,
                    Sort = request.Sort == SortMode.Relevance ? SortMode.Date : request.Sort,
                    ReverseSort = request.ReverseSort,
                    Offset = request.Offset,
                    Limit = request.Limit,
                    IncludeMatchedFields = false,
                },
                cancellationToken).ConfigureAwait(false);
            return new MediaSearchResults(listed.Hits, listed.TotalCount, [], SearchMode.Browse, SemanticSearchStatus.NotNeeded);
        }

        var (vector, status) = await EncodeAsync(text, cancellationToken).ConfigureAwait(false);
        var results = await index.SearchAsync(
            new SearchQuery
            {
                Text = text,
                Vector = vector,
                Filter = filter,
                Sort = request.Sort,
                ReverseSort = request.ReverseSort,
                Offset = request.Offset,
                Limit = request.Limit,
                IncludeMatchedFields = request.IncludeMatchedFields,
                RelevanceCut = vector is null ? null : await FindCutAsync(cancellationToken).ConfigureAwait(false),
                IncludeLessRelevant = request.ShowLessRelevant,
            },
            cancellationToken).ConfigureAwait(false);

        if (results.VectorSearchSkipped)
        {
            status = SemanticSearchStatus.IndexNotReady;
        }

        var mode = (status == SemanticSearchStatus.Used, results.Terms.Count > 0) switch
        {
            (true, true) => SearchMode.Hybrid,
            (true, false) => SearchMode.Semantic,
            _ => SearchMode.Keyword,
        };
        return new MediaSearchResults(results.Hits, results.TotalCount, results.Terms, mode, status, results.LessRelevantCount, results.SkippedCount);
    }

    // No relevance cut (decided for E09-S04): the text thresholds don't fit image-to-image similarities, which are much
    // higher; E09-S05 measures one. The index returns at most its vector candidate limit, ranked by similarity.
    private async Task<MediaSearchResults> SearchByImageAsync(SearchMediaQuery request, ReferenceImage image, SearchFilter filter, CancellationToken cancellationToken)
    {
        var (vector, status) = await EncodeImageAsync(image, cancellationToken).ConfigureAwait(false);
        if (vector is null)
        {
            return new MediaSearchResults([], 0, [], SearchMode.Image, status);
        }

        var results = await index.SearchAsync(
            new SearchQuery
            {
                Vector = vector,
                Filter = filter,
                Sort = request.Sort,
                ReverseSort = request.ReverseSort,
                Offset = request.Offset,
                Limit = request.Limit,
            },
            cancellationToken).ConfigureAwait(false);

        // Without a vector the index would list every item, which isn't an answer to "find this picture".
        return results.VectorSearchSkipped
            ? new MediaSearchResults([], 0, [], SearchMode.Image, SemanticSearchStatus.IndexNotReady)
            : new MediaSearchResults(results.Hits, results.TotalCount, [], SearchMode.Image, SemanticSearchStatus.Used, SkippedCount: results.SkippedCount);
    }

    // The same provider the encoder picks: the active search model's text embedder (E06-S07-T05).
    private async Task<SemanticRelevanceCut?> FindCutAsync(CancellationToken cancellationToken) =>
        await encoder.FindTextProviderAsync(cancellationToken).ConfigureAwait(false) is { } provider ? SemanticRelevanceThresholds.For(provider.Model) : null;

    private async Task<(SearchVector? Vector, SemanticSearchStatus Status)> EncodeAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            var vector = await encoder.EncodeTextAsync(text, cancellationToken).ConfigureAwait(false);
            return vector is null ? (null, SemanticSearchStatus.Unavailable) : (vector, SemanticSearchStatus.Used);
        }
        catch (AiProviderException exception) when (exception.Kind == AiFailureKind.ModelMissing)
        {
            return (null, SemanticSearchStatus.ModelMissing);
        }
        catch (AiProviderException exception)
        {
            logger.LogWarning(exception, "Encoding a search query failed; searching by keyword only");
            return (null, SemanticSearchStatus.Failed);
        }
    }

    private async Task<(SearchVector? Vector, SemanticSearchStatus Status)> EncodeImageAsync(ReferenceImage image, CancellationToken cancellationToken)
    {
        try
        {
            var vector = await encoder.EncodeImageAsync(image.Image, image.StoredVector, cancellationToken).ConfigureAwait(false);
            return vector is null ? (null, SemanticSearchStatus.Unavailable) : (vector, SemanticSearchStatus.Used);
        }
        catch (AiProviderException exception) when (exception.Kind == AiFailureKind.ModelMissing)
        {
            return (null, SemanticSearchStatus.ModelMissing);
        }
        catch (AiProviderException exception)
        {
            logger.LogWarning(exception, "Encoding the reference image {Name} failed", image.Name);
            return (null, SemanticSearchStatus.Failed);
        }
    }
}
