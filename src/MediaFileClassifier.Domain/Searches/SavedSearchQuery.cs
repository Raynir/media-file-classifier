using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.Domain.Searches;

/// <summary>
/// What kind of search a saved search runs (E09-S09).
/// </summary>
public enum SavedSearchKind
{
    /// <summary>
    /// The text search, with its operators (E09-S10), or the filters alone when there is no text.
    /// </summary>
    Text,

    /// <summary>
    /// The image-to-image search from a reference picture (E09-S04).
    /// </summary>
    Image,

    /// <summary>
    /// "Find similar" to one or several items (E09-S03, E09-S11).
    /// </summary>
    Similar,
}

/// <summary>
/// The search a saved search stores (E09-S09-T01): everything needed to run it again exactly. The browse scope isn't
/// part of it: a saved search runs over the whole library (DNEW, MFC-535).
/// </summary>
/// <remarks>
/// Invariants: a text search has no image or items; an image search has its embedding, the model that made it and a
/// small copy of the picture, and no text or items; a "find similar" search has at least one item and no text or image.
/// </remarks>
public sealed record SavedSearchQuery
{
    private SavedSearchQuery(SavedSearchKind kind)
    {
        Kind = kind;
    }

    /// <summary>
    /// Gets the kind of search.
    /// </summary>
    public SavedSearchKind Kind { get; }

    /// <summary>
    /// Gets the text as typed, operators included (D022, E09-S10); empty for an image or "find similar" search.
    /// </summary>
    public string Text { get; private init; } = string.Empty;

    /// <summary>
    /// Gets the active filters as JSON (the filter state format of E10-S01-T02), or <see langword="null"/> for none.
    /// </summary>
    public string? FiltersJson { get; private init; }

    /// <summary>
    /// Gets the order of the results.
    /// </summary>
    public SortMode Sort { get; private init; } = SortMode.Relevance;

    /// <summary>
    /// Gets whether the order runs descending: Z to A, newest, largest first.
    /// </summary>
    public bool SortDescending { get; private init; } = true;

    /// <summary>
    /// Gets the field the results are sorted by, if <see cref="Sort"/> is <see cref="SortMode.CustomField"/>. The field
    /// may have been deleted since; it stays here, so the order returns if the deletion is undone.
    /// </summary>
    public Id<CustomField>? SortFieldId { get; private init; }

    /// <summary>
    /// Gets the items of a "find similar" search, the first one first; empty for other kinds.
    /// </summary>
    public IReadOnlyList<Id<MediaItem>> SimilarItemIds { get; private init; } = [];

    /// <summary>
    /// Gets the first item's file name, for the default name and the chip of a "find similar" search.
    /// </summary>
    public string? SimilarName { get; private init; }

    /// <summary>
    /// Gets the reference picture's file name, for an image search.
    /// </summary>
    public string? ImageName { get; private init; }

    /// <summary>
    /// Gets the reference picture's embedding, as the search model made it, for an image search (E09-S09 AC).
    /// </summary>
    public ReadOnlyMemory<float>? ImageEmbedding { get; private init; }

    /// <summary>
    /// Gets the model whose vector space <see cref="ImageEmbedding"/> is in (D067).
    /// </summary>
    public Id<ModelRegistration>? ImageModelId { get; private init; }

    /// <summary>
    /// Gets a small copy of the reference picture (about 256 px on its long side), so the search still runs after the
    /// search model changes and the original moved (DNEW, MFC-535).
    /// </summary>
    public ReadOnlyMemory<byte>? ImageCopy { get; private init; }

    /// <summary>
    /// Creates a text search, or a search by filters alone when the text is empty.
    /// </summary>
    /// <param name="text">The text as typed; <see langword="null"/> or blank for none.</param>
    /// <param name="filtersJson">The filters as JSON, or <see langword="null"/>.</param>
    /// <param name="sort">The order.</param>
    /// <param name="descending">Whether the order runs descending.</param>
    /// <returns>The search.</returns>
    public static SavedSearchQuery ForText(string? text, string? filtersJson, SortMode sort, bool descending) =>
        new(SavedSearchKind.Text)
        {
            Text = string.IsNullOrWhiteSpace(text) ? string.Empty : text,
            FiltersJson = Blank(filtersJson),
            Sort = sort,
            SortDescending = descending,
        };

    /// <summary>
    /// Creates an image-to-image search.
    /// </summary>
    /// <param name="imageName">The picture's file name.</param>
    /// <param name="embedding">Its embedding.</param>
    /// <param name="modelId">The model that made the embedding.</param>
    /// <param name="copy">A small copy of the picture.</param>
    /// <param name="filtersJson">The filters as JSON, or <see langword="null"/>.</param>
    /// <param name="sort">The order.</param>
    /// <param name="descending">Whether the order runs descending.</param>
    /// <returns>The search.</returns>
    /// <exception cref="ArgumentException">The name is blank, or the embedding or copy is empty.</exception>
    public static SavedSearchQuery ForImage(
        string imageName,
        ReadOnlyMemory<float> embedding,
        Id<ModelRegistration> modelId,
        ReadOnlyMemory<byte> copy,
        string? filtersJson,
        SortMode sort,
        bool descending)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageName);
        if (embedding.IsEmpty)
        {
            throw new ArgumentException("The embedding is empty.", nameof(embedding));
        }

        if (copy.IsEmpty)
        {
            throw new ArgumentException("The picture's copy is empty.", nameof(copy));
        }

        return new(SavedSearchKind.Image)
        {
            ImageName = imageName,
            ImageEmbedding = embedding.ToArray(),
            ImageModelId = modelId,
            ImageCopy = copy.ToArray(),
            FiltersJson = Blank(filtersJson),
            Sort = sort,
            SortDescending = descending,
        };
    }

    /// <summary>
    /// Creates a "find similar" search.
    /// </summary>
    /// <param name="itemIds">The items, the first one first.</param>
    /// <param name="name">The first item's file name.</param>
    /// <param name="filtersJson">The filters as JSON, or <see langword="null"/>.</param>
    /// <param name="sort">The order.</param>
    /// <param name="descending">Whether the order runs descending.</param>
    /// <returns>The search.</returns>
    /// <exception cref="ArgumentException">There are no items, or the name is blank.</exception>
    public static SavedSearchQuery ForSimilar(IReadOnlyList<Id<MediaItem>> itemIds, string name, string? filtersJson, SortMode sort, bool descending)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var distinct = itemIds.Distinct().ToArray();
        if (distinct.Length == 0)
        {
            throw new ArgumentException("A \"find similar\" search needs at least one item.", nameof(itemIds));
        }

        return new(SavedSearchKind.Similar)
        {
            SimilarItemIds = distinct,
            SimilarName = name,
            FiltersJson = Blank(filtersJson),
            Sort = sort,
            SortDescending = descending,
        };
    }

    /// <summary>
    /// Rebuilds a search from stored values, as the repository reads them. Values that don't belong to the kind are
    /// dropped; a stored search that lost what its kind needs comes back as a text search.
    /// </summary>
    /// <param name="kind">The kind.</param>
    /// <param name="text">The text.</param>
    /// <param name="filtersJson">The filters as JSON.</param>
    /// <param name="sort">The order.</param>
    /// <param name="descending">Whether the order runs descending.</param>
    /// <param name="similarItemIds">The items of a "find similar" search.</param>
    /// <param name="similarName">The first item's name.</param>
    /// <param name="imageName">The picture's name.</param>
    /// <param name="imageEmbedding">The picture's embedding.</param>
    /// <param name="imageModelId">The embedding's model.</param>
    /// <param name="imageCopy">The picture's small copy.</param>
    /// <returns>The search.</returns>
    public static SavedSearchQuery FromStored(
        SavedSearchKind kind,
        string? text,
        string? filtersJson,
        SortMode sort,
        bool descending,
        IReadOnlyList<Id<MediaItem>>? similarItemIds,
        string? similarName,
        string? imageName,
        ReadOnlyMemory<float>? imageEmbedding,
        Id<ModelRegistration>? imageModelId,
        ReadOnlyMemory<byte>? imageCopy)
    {
        if (kind == SavedSearchKind.Image
            && !string.IsNullOrWhiteSpace(imageName)
            && imageEmbedding is { IsEmpty: false } embedding
            && imageModelId is { } modelId
            && imageCopy is { IsEmpty: false } copy)
        {
            return ForImage(imageName, embedding, modelId, copy, filtersJson, sort, descending);
        }

        if (kind == SavedSearchKind.Similar && similarItemIds is { Count: > 0 } items)
        {
            return ForSimilar(items, string.IsNullOrWhiteSpace(similarName) ? "?" : similarName, filtersJson, sort, descending);
        }

        return ForText(kind == SavedSearchKind.Text ? text : null, filtersJson, sort, descending);
    }

    /// <summary>
    /// Names the field a <see cref="SortMode.CustomField"/> order sorts by.
    /// </summary>
    /// <param name="fieldId">The field.</param>
    /// <returns>The same search with the field; any other order has none, so it stays as it is.</returns>
    public SavedSearchQuery WithSortField(Id<CustomField>? fieldId) => Sort == SortMode.CustomField ? this with { SortFieldId = fieldId } : this;

    /// <inheritdoc />
    public bool Equals(SavedSearchQuery? other) =>
        other is not null
        && Kind == other.Kind
        && Text == other.Text
        && FiltersJson == other.FiltersJson
        && Sort == other.Sort
        && SortDescending == other.SortDescending
        && SortFieldId == other.SortFieldId
        && SimilarItemIds.SequenceEqual(other.SimilarItemIds)
        && SimilarName == other.SimilarName
        && ImageName == other.ImageName
        && ImageModelId == other.ImageModelId
        && SameSpan(ImageEmbedding, other.ImageEmbedding)
        && SameSpan(ImageCopy, other.ImageCopy);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Kind, Text, FiltersJson, Sort, SortDescending, SimilarItemIds.Count, ImageName);

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static bool SameSpan<T>(ReadOnlyMemory<T>? left, ReadOnlyMemory<T>? right)
        where T : IEquatable<T> =>
        left is { } l ? right is { } r && l.Span.SequenceEqual(r.Span) : right is null;
}
