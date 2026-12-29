using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.UseCases.SavedSearches;

/// <summary>
/// Turns the search set up in the app into what a saved search stores, and back (E09-S09-T01). An image search keeps the
/// picture's embedding, its model and a small copy; a "find similar" search keeps its items, and opening it drops the
/// items forgotten since. Filters that no longer exist drop out when read (D785).
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="encoder">Encodes the reference picture, or hands back its stored embedding.</param>
/// <param name="copier">Makes the picture's small copy.</param>
/// <param name="serializer">Writes and reads the filters.</param>
/// <param name="customFields">The filters of custom fields, or <see langword="null"/> for none.</param>
public sealed class SavedSearchConverter(
    ILibrarySession session,
    SemanticQueryEncoder encoder,
    ISearchImageCopier copier,
    FilterStateSerializer serializer,
    CustomFieldFilters? customFields = null)
{
    /// <summary>
    /// The media type of a stored copy.
    /// </summary>
    public const string CopyMediaType = "image/webp";

    /// <summary>
    /// Makes what a saved search stores from a search.
    /// </summary>
    /// <param name="search">The search.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored search, or <see langword="null"/> for an image search whose picture couldn't be encoded or
    /// copied, e.g. because no image search model is installed.</returns>
    public async Task<SavedSearchQuery?> ToQueryAsync(SearchDefinition search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);

        var filters = search.Filters.IsEmpty ? null : FilterStateSerializer.Serialize(search.Filters);
        var (sort, descending) = (search.Sort.Mode, search.Sort.Descending);
        if (search.Similar is { } similar)
        {
            return SavedSearchQuery.ForSimilar(similar.ItemIds, similar.Name, filters, sort, descending).WithSortField(search.Sort.FieldId);
        }

        if (search.Image is not { } image)
        {
            return SavedSearchQuery.ForText(search.Text, filters, sort, descending).WithSortField(search.Sort.FieldId);
        }

        SearchVector? vector;
        try
        {
            vector = await encoder.EncodeImageAsync(image.Image, image.StoredVector, cancellationToken).ConfigureAwait(false);
        }
        catch (AiProviderException)
        {
            return null;
        }

        if (vector is null || vector.Vector.IsEmpty)
        {
            return null;
        }

        // A picture that is its small copy already (from a saved search or the history) comes back as it is.
        var copy = await copier.CopyAsync(image.Image.Data, cancellationToken).ConfigureAwait(false);
        return copy is null ? null : SavedSearchQuery.ForImage(image.Name, vector.Vector, vector.ModelId, copy, filters, sort, descending).WithSortField(search.Sort.FieldId);
    }

    /// <summary>
    /// Makes the search a saved search runs.
    /// </summary>
    /// <param name="query">The stored search.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The search, or <see langword="null"/> for a "find similar" search whose items are all gone, or with no
    /// library open.</returns>
    public async Task<SearchDefinition?> ToDefinitionAsync(SavedSearchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (session.Current is not { } library)
        {
            return null;
        }

        var (filters, _) = await ReadFiltersAsync(query).ConfigureAwait(false);
        var sort = new SortChoice(query.Sort, query.SortDescending) { FieldId = query.SortFieldId };
        switch (query.Kind)
        {
            case SavedSearchKind.Similar:
                var summaries = (await library.Items.GetSummariesByIdsAsync(query.SimilarItemIds, cancellationToken).ConfigureAwait(false))
                    .ToDictionary(summary => summary.Id);
                var items = query.SimilarItemIds.Where(summaries.ContainsKey).ToList();
                if (items.Count == 0)
                {
                    return null;
                }

                var first = summaries[items[0]];
                return new SearchDefinition(string.Empty, filters, sort, Similar: new SimilarSource(first.Id, first.FileName, first.FileModifiedAt) { ItemIds = items });

            case SavedSearchKind.Image:
                var vector = SearchVector.FromVector(query.ImageModelId!.Value, query.ImageEmbedding!.Value.Span);
                var picture = new AiImage(query.ImageCopy!.Value, CopyMediaType, query.ImageName);
                return new SearchDefinition(string.Empty, filters, sort, Image: new ReferenceImage(picture, query.ImageName!) { StoredVector = vector });

            default:
                return new SearchDefinition(query.Text, filters, sort);
        }
    }

    /// <summary>
    /// Tells whether a saved search filters by a custom field or choice that is gone, so opening it can say so.
    /// </summary>
    /// <param name="query">The stored search.</param>
    /// <returns>Whether part of its filters is ignored.</returns>
    public async Task<bool> IsFieldGoneAsync(SavedSearchQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return (await ReadFiltersAsync(query).ConfigureAwait(false)).IsFieldGone;
    }

    private async Task<(FilterState Filters, bool IsFieldGone)> ReadFiltersAsync(SavedSearchQuery query)
    {
        if (customFields is not null)
        {
            await customFields.EnsureLoadedAsync().ConfigureAwait(false);
        }

        var filters = serializer.Deserialize(query.FiltersJson, out var isFieldGone);
        return (filters, isFieldGone);
    }
}
