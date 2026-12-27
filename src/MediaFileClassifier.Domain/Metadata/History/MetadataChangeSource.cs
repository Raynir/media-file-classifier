namespace MediaFileClassifier.Domain.Metadata.History;

/// <summary>
/// Where a logged value came from (E07-S07). The numbers are stored in the library, so they never change.
/// </summary>
public enum MetadataChangeSource
{
    /// <summary>No layer had a value, or the item didn't have the tag.</summary>
    None = 0,

    /// <summary>The file.</summary>
    Technical = 1,

    /// <summary>An AI run.</summary>
    AI = 2,

    /// <summary>The user wrote it.</summary>
    Edited = 3,

    /// <summary>The user accepted it from an AI run.</summary>
    Accepted = 4,

    /// <summary>The user rejected the tag.</summary>
    Rejected = 5,
}
