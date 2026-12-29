using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.FindSimilar;

/// <summary>
/// Runs <see cref="FindSimilarQuery"/>: a vector search from the item's own embedding
/// (<see cref="SearchVector.FromItems"/>), so nothing is encoded. An item without an embedding comes back as
/// <see cref="SemanticSearchStatus.NotAnalyzed"/>, for "Analyze now" (D036). Once the library has an active search
/// model, only its vectors are compared, and an item with only older vectors comes back as
/// <see cref="SemanticSearchStatus.Outdated"/> (D051, E06-S07-T05). With several items (E09-S11) the query is the
/// normalised mean of the vectors of those that have one; the others are ignored, and the status is NotAnalyzed or
/// Outdated only when none of them has a usable vector.
/// </summary>
/// <param name="index">The search index.</param>
/// <param name="session">The open library, to read the item's embeddings.</param>
/// <param name="filters">The registered filters, for the request's <see cref="FindSimilarQuery.Filters"/>.</param>
public sealed class FindSimilarQueryHandler(ISearchIndex index, ILibrarySession session, FilterRegistry filters) : IRequestHandler<FindSimilarQuery, MediaSearchResults>
{
    /// <inheritdoc />
    public async Task<MediaSearchResults> Handle(FindSimilarQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library)
        {
            return Empty(SemanticSearchStatus.Unavailable);
        }

        if (request.ItemIds.Count == 0)
        {
            return Empty(SemanticSearchStatus.NotAnalyzed);
        }

        var itemIds = request.ItemIds.Distinct().ToList();
        if (await PlanAsync(library, request, filters, cancellationToken).ConfigureAwait(false) is not { } query)
        {
            return Empty(await MissingStatusAsync(library, itemIds, cancellationToken).ConfigureAwait(false));
        }

        var results = await index.SearchAsync(query, cancellationToken).ConfigureAwait(false);
        if (results.VectorSearchSkipped)
        {
            return new MediaSearchResults(results.Hits, results.TotalCount, [], SearchMode.Similar, SemanticSearchStatus.IndexNotReady, SkippedCount: results.SkippedCount);
        }

        // None of the items has a vector of the model: they are not analyzed, or only with an older model.
        if (results.QueryItemsUsed == 0)
        {
            return Empty(await MissingStatusAsync(library, itemIds, cancellationToken).ConfigureAwait(false));
        }

        return new MediaSearchResults(results.Hits, results.TotalCount, [], SearchMode.Similar, SemanticSearchStatus.Used, SkippedCount: results.SkippedCount)
        {
            LimitReached = results.LimitReached,
            UsedItemCount = itemIds.Count > 1 ? results.QueryItemsUsed : 0,
        };
    }

    /// <summary>
    /// Makes the index's query of a search, for the results and for the facet counts.
    /// </summary>
    /// <param name="library">The open library.</param>
    /// <param name="request">The search.</param>
    /// <param name="filters">The registered filters.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The query, or <see langword="null"/> if no item has a vector to search with.</returns>
    internal static async Task<SearchQuery?> PlanAsync(IOpenLibrary library, FindSimilarQuery request, FilterRegistry filters, CancellationToken cancellationToken)
    {
        var itemIds = request.ItemIds.Distinct().ToList();
        return itemIds.Count == 0 || await ChooseModelAsync(library, itemIds, cancellationToken).ConfigureAwait(false) is not { } model
            ? null
            : new SearchQuery
            {
                Vector = SearchVector.FromItems(model, itemIds),
                Filter = request.Filters.ApplyTo(request.Filter, filters),
                Sort = request.Sort,
                ReverseSort = request.ReverseSort,
                SortFieldId = request.SortFieldId,
                Offset = request.Offset,
                Limit = request.Limit,
                IncludeMatchedFields = false,
            };
    }

    // The model whose vectors the query is in. During a model migration (E06-S07-T05) it is the active search model,
    // and with a single model in use it is that one: neither needs a read per item, which a large selection would
    // repeat on every page. Only when the library mixes models without an active one does it read the items'
    // embeddings, for the model most of them were analyzed with (the first one's on a tie).
    private static async Task<Id<ModelRegistration>?> ChooseModelAsync(IOpenLibrary library, IReadOnlyList<Id<MediaItem>> itemIds, CancellationToken cancellationToken)
    {
        if (library.Library.Settings.ActiveSearchModelId is { } active)
        {
            return active;
        }

        var inUse = await library.Embeddings.GetModelsInUseAsync(cancellationToken).ConfigureAwait(false);
        if (inUse.Count <= 1)
        {
            return inUse.Count == 0 ? null : inUse[0];
        }

        var imageModels = new List<Id<ModelRegistration>>();
        foreach (var itemId in itemIds)
        {
            var embeddings = await library.Embeddings.GetAsync(itemId, cancellationToken).ConfigureAwait(false);
            if (PickModel(embeddings) is { } itemModel)
            {
                imageModels.Add(itemModel);
            }
        }

        return imageModels.Count == 0 ? null : imageModels.GroupBy(model => model).OrderByDescending(group => group.Count()).First().Key;
    }

    // Why no item gave a vector: Outdated when one has image vectors of another model only, else NotAnalyzed. It stops at
    // the first such item, and the list of results is empty here, so a page is not read again and again.
    private static async Task<SemanticSearchStatus> MissingStatusAsync(IOpenLibrary library, IReadOnlyList<Id<MediaItem>> itemIds, CancellationToken cancellationToken)
    {
        foreach (var itemId in itemIds)
        {
            var embeddings = await library.Embeddings.GetAsync(itemId, cancellationToken).ConfigureAwait(false);
            if (embeddings.Any(embedding => embedding.Kind == EmbeddingKind.Image))
            {
                return SemanticSearchStatus.Outdated;
            }
        }

        return SemanticSearchStatus.NotAnalyzed;
    }

    // The model of the item's newest item-level vector (a still's only vector, a video's mean, D228), else of its
    // newest keyframe vector. During a model migration (E06-S07-T05) the active search model's vectors win instead.
    private static Id<ModelRegistration>? PickModel(IReadOnlyList<Embedding> embeddings) =>
        embeddings
            .Where(embedding => embedding.Kind == EmbeddingKind.Image)
            .OrderBy(embedding => embedding.KeyframeId is null ? 0 : 1)
            .ThenByDescending(embedding => embedding.CreatedAt)
            .Select(embedding => (Id<ModelRegistration>?)embedding.ModelId)
            .FirstOrDefault();

    private static MediaSearchResults Empty(SemanticSearchStatus status) => new([], 0, [], SearchMode.Similar, status);
}
