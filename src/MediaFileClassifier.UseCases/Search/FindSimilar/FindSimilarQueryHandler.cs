using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Domain.Identity;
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

        // Each item's image vectors; an item with none is left out of the query (E09-S11).
        var imageModels = new List<Id<ModelRegistration>>();
        var activeModelItems = 0;
        var active = library.Library.Settings.ActiveSearchModelId;
        foreach (var itemId in request.ItemIds.Distinct())
        {
            var embeddings = await library.Embeddings.GetAsync(itemId, cancellationToken).ConfigureAwait(false);
            if (PickModel(embeddings) is { } itemModel)
            {
                imageModels.Add(itemModel);
            }

            if (active is { } activeId && embeddings.Any(embedding => embedding.Kind == EmbeddingKind.Image && embedding.ModelId == activeId))
            {
                activeModelItems++;
            }
        }

        if (imageModels.Count == 0)
        {
            return Empty(SemanticSearchStatus.NotAnalyzed);
        }

        // During a model migration (E06-S07-T05) the active search model's vectors win; otherwise the model most
        // of the items were analyzed with, the first one's on a tie.
        Id<ModelRegistration> modelId;
        if (active is { } activeModel)
        {
            if (activeModelItems == 0)
            {
                return Empty(SemanticSearchStatus.Outdated);
            }

            modelId = activeModel;
        }
        else
        {
            modelId = imageModels.GroupBy(model => model).OrderByDescending(group => group.Count()).First().Key;
        }

        var results = await index.SearchAsync(
            new SearchQuery
            {
                Vector = SearchVector.FromItems(modelId, request.ItemIds),
                Filter = request.Filters.ApplyTo(request.Filter, filters),
                Sort = request.Sort,
                ReverseSort = request.ReverseSort,
                Offset = request.Offset,
                Limit = request.Limit,
                IncludeMatchedFields = false,
            },
            cancellationToken).ConfigureAwait(false);
        var status = results.VectorSearchSkipped ? SemanticSearchStatus.IndexNotReady : SemanticSearchStatus.Used;
        return new MediaSearchResults(results.Hits, results.TotalCount, [], SearchMode.Similar, status, SkippedCount: results.SkippedCount);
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
