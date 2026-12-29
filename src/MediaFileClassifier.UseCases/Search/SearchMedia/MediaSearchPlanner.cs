using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.Query;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Search.SearchMedia;

/// <summary>
/// A search ready for the search index.
/// </summary>
/// <param name="Query">The index's query, or <see langword="null"/> if there's nothing to search with.</param>
/// <param name="Filters">The filters that apply: the panel's, with those written as operators in the text.</param>
/// <param name="BaseFilter">The query's filter without <paramref name="Filters"/>.</param>
/// <param name="Status">What the semantic side did, before the index ran.</param>
internal sealed record MediaSearchPlan(SearchQuery? Query, FilterState Filters, SearchFilter BaseFilter, SemanticSearchStatus Status);

/// <summary>
/// Turns a <see cref="SearchMediaQuery"/> into a query of the search index, for the results and for the facet counts, so
/// both are about the same items.
/// </summary>
/// <param name="encoder">The query encoder.</param>
/// <param name="filters">The registered filters.</param>
/// <param name="operators">Maps the operators in the text.</param>
/// <param name="logger">Logger.</param>
internal sealed class MediaSearchPlanner(SemanticQueryEncoder encoder, FilterRegistry filters, QueryMapper operators, ILogger logger)
{
    /// <summary>
    /// Plans a search.
    /// </summary>
    /// <param name="request">The search.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The plan.</returns>
    public async Task<MediaSearchPlan> PlanAsync(SearchMediaQuery request, CancellationToken cancellationToken)
    {
        var page = new SearchQuery { Sort = request.Sort, ReverseSort = request.ReverseSort, SortFieldId = request.SortFieldId, Offset = request.Offset, Limit = request.Limit };
        if (request.ReferenceImage is { } image)
        {
            // No relevance cut (decided for E09-S04): the text thresholds don't fit image-to-image similarities, which are much
            // higher; E09-S05 measures one. The index returns at most its vector candidate limit, ranked by similarity.
            var (imageVector, imageStatus) = await EncodeImageAsync(image, cancellationToken).ConfigureAwait(false);
            return new MediaSearchPlan(
                imageVector is null ? null : page with { Vector = imageVector, Filter = request.Filters.ApplyTo(request.Filter, filters) },
                request.Filters,
                request.Filter,
                imageStatus);
        }

        // Operators in the text (E09-S10) set filters, replacing the panel's value for the same filter, and add
        // conditions on the indexed text; the words left are searched as before.
        var query = await operators.MapAsync(QueryParser.Parse(SearchText.Normalise(request.Text)), cancellationToken).ConfigureAwait(false);
        var state = query.ApplyTo(request.Filters);
        var baseFilter = query.ApplyTo(request.Filter);
        var filter = state.ApplyTo(baseFilter, filters);
        var text = query.Text;
        if (text.Length == 0)
        {
            var browse = page with { Filter = filter, Sort = request.Sort == SortMode.Relevance ? SortMode.Date : request.Sort, IncludeMatchedFields = false };
            return new MediaSearchPlan(browse, state, baseFilter, SemanticSearchStatus.NotNeeded);
        }

        var (vector, status) = await EncodeAsync(text, cancellationToken).ConfigureAwait(false);
        var search = page with
        {
            Text = text,
            Vector = vector,
            Filter = filter,
            IncludeMatchedFields = request.IncludeMatchedFields,
            RelevanceCut = vector is null ? null : await FindCutAsync(cancellationToken).ConfigureAwait(false),
            IncludeLessRelevant = request.ShowLessRelevant,
        };
        return new MediaSearchPlan(search, state, baseFilter, status);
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
