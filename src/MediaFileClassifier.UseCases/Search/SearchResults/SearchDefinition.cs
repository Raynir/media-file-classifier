using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;

namespace MediaFileClassifier.UseCases.Search.SearchResults;

/// <summary>
/// A whole search as the user set it up (E09-S09-T01): the text with its operators, or a reference picture, or the items
/// of a "find similar" search; the filters; and the order. It's what a saved search stores and what opening one puts back,
/// so equal definitions run the same search. The browse scope isn't part of it.
/// </summary>
/// <param name="Text">The text as typed, operators included; empty for an image or "find similar" search.</param>
/// <param name="Filters">The active filters.</param>
/// <param name="Sort">The order of the results.</param>
/// <param name="Image">The reference picture, or <see langword="null"/>.</param>
/// <param name="Similar">The items of a "find similar" search, or <see langword="null"/>.</param>
public sealed record SearchDefinition(string Text, FilterState Filters, SortChoice Sort, ReferenceImage? Image = null, SimilarSource? Similar = null)
{
    /// <summary>
    /// Gets a value indicating whether there's anything to save: text, a picture, "find similar" items or a filter (D783).
    /// </summary>
    public bool HasContent => Text.Trim().Length > 0 || Image is not null || Similar is not null || !Filters.Remove(ItemListValue.FilterId).IsEmpty;

    /// <summary>
    /// Gets a value indicating whether the definition searches for something (text, a picture or items), so its order is
    /// the search order; otherwise it browses with filters in the browse order.
    /// </summary>
    public bool IsSearchContext => Text.Trim().Length > 0 || Image is not null || Similar is not null;

    /// <summary>
    /// Tells whether another definition runs the same search: same text, filters, order and items, and the same picture
    /// by name and stored embedding or by instance.
    /// </summary>
    /// <param name="other">The other definition.</param>
    /// <returns>Whether they run the same search.</returns>
    public bool IsSameSearch(SearchDefinition? other) =>
        other is not null
        && Text == other.Text
        && Filters.Equals(other.Filters)
        && Sort == other.Sort
        && Equals(Similar, other.Similar)
        && SameImage(Image, other.Image);

    private static bool SameImage(ReferenceImage? left, ReferenceImage? right) =>
        ReferenceEquals(left, right)
        || (left is not null && right is not null && left.Name == right.Name
            && left.StoredVector is { } leftVector && right.StoredVector is { } rightVector
            && leftVector.ModelId == rightVector.ModelId && leftVector.Vector.Span.SequenceEqual(rightVector.Vector.Span));
}
