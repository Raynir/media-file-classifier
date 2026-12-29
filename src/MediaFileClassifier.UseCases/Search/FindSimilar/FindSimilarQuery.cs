using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.FindSimilar;

/// <summary>
/// "Find similar" (E09-S03-T01): the items that look like one item, by its stored embedding, most similar first.
/// The item itself isn't a result; the browser shows it first, marked Source (D053). A video or an animated image is
/// compared by its item-level vector. There's no relevance cut: the nearest candidates are all shown. With several
/// items (E09-S11) the query is the mean of their vectors, and none of them is a result.
/// </summary>
/// <param name="ItemIds">The items to find similar items to; at least one.</param>
public sealed record FindSimilarQuery(IReadOnlyList<Id<MediaItem>> ItemIds) : IRequest<MediaSearchResults>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FindSimilarQuery"/> class for one item.
    /// </summary>
    /// <param name="itemId">The item to find similar items to.</param>
    public FindSimilarQuery(Id<MediaItem> itemId)
        : this([itemId])
    {
    }

    /// <summary>
    /// Gets the structured filters, such as the browse scope.
    /// </summary>
    public SearchFilter Filter { get; init; } = SearchFilter.None;

    /// <summary>
    /// Gets the active filters (E10-S01). They apply on top of <see cref="Filter"/>.
    /// </summary>
    public FilterState Filters { get; init; } = FilterState.Empty;

    /// <summary>
    /// Gets the order; <see cref="SortMode.Relevance"/> is most similar first.
    /// </summary>
    public SortMode Sort { get; init; } = SortMode.Relevance;

    /// <summary>
    /// Gets whether to reverse the sort's natural direction (see <see cref="SearchQuery.ReverseSort"/>).
    /// </summary>
    public bool ReverseSort { get; init; }

    /// <summary>
    /// Gets the field <see cref="SortMode.CustomField"/> sorts by.
    /// </summary>
    public Id<CustomField>? SortFieldId { get; init; }

    /// <summary>
    /// Gets the number of results to skip.
    /// </summary>
    public int Offset { get; init; }

    /// <summary>
    /// Gets the page size, from 1 to <see cref="SearchQuery.MaxLimit"/>.
    /// </summary>
    public int Limit { get; init; } = 100;
}
