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

    /// <summary>
    /// The values of one of the user's own fields (E07-S06), largest first; a Choice field by the order of its choices.
    /// Items without a value come last in both directions. It means nothing without the field.
    /// </summary>
    CustomField,
}
