namespace MediaFileClassifier.Infrastructure.Abstractions.Review;

/// <summary>
/// The order of the review queue (E08-S01). Ties on the import time are broken by item ID, so the order is total.
/// "Lowest confidence first" is added with confidence indicators (E08-S05).
/// </summary>
public enum ReviewQueueOrder
{
    /// <summary>
    /// The newest import first, the default.
    /// </summary>
    NewestImportFirst = 0,

    /// <summary>
    /// The oldest import first.
    /// </summary>
    OldestImportFirst = 1,
}
