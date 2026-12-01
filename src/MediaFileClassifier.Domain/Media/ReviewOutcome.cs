namespace MediaFileClassifier.Domain.Media;

/// <summary>
/// How the user ended the review of a <see cref="ReviewStatus.Reviewed"/> item (D021, E08-S01). Stored as a number, so
/// the values never change.
/// </summary>
public enum ReviewOutcome
{
    /// <summary>
    /// The user confirmed the item's effective AI values as they are (D020 origin Accepted).
    /// </summary>
    Accepted = 0,

    /// <summary>
    /// The user changed the item's metadata in the review editor and saved it (D019).
    /// </summary>
    Edited = 1,

    /// <summary>
    /// The user rejected the item's active AI run: its AI text and tags stop being effective (D021).
    /// </summary>
    Rejected = 2,
}
