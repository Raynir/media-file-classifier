namespace MediaFileClassifier.Domain.Media;

/// <summary>
/// Whether the user has reviewed an item's AI results (D021, E08). A reviewed item also has a <see cref="ReviewOutcome"/>.
/// Stored as a number, so the values never change.
/// </summary>
public enum ReviewStatus
{
    /// <summary>
    /// Not reviewed yet, or a new analysis run changed the item's effective values since the last review.
    /// </summary>
    Unreviewed = 0,

    /// <summary>
    /// The user accepted, edited or rejected the item in review mode; <see cref="MediaItem.ReviewOutcome"/> says which.
    /// </summary>
    Reviewed = 1,
}
