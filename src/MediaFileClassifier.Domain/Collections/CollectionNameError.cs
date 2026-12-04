namespace MediaFileClassifier.Domain.Collections;

/// <summary>
/// Why a collection name can't be used.
/// </summary>
public enum CollectionNameError
{
    /// <summary>The name is empty or only white space.</summary>
    Blank,

    /// <summary>The name is longer than <see cref="Collection.MaxNameLength"/>.</summary>
    TooLong,

    /// <summary>A sibling collection already has the name, ignoring case.</summary>
    Taken,
}
