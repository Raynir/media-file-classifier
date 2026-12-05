namespace MediaFileClassifier.Domain.Searches;

/// <summary>
/// Order of search results (spec 1.7).
/// </summary>
public enum SortMode
{
    Relevance,
    Name,

    /// <summary>
    /// Date taken, falling back to the file modification date.
    /// </summary>
    Date,

    Size,

    /// <summary>
    /// When the item was added to the library.
    /// </summary>
    ImportDate,

    /// <summary>
    /// The user's own order of an open collection's items (E11-S03). It means nothing without a collection.
    /// </summary>
    Manual,
}
