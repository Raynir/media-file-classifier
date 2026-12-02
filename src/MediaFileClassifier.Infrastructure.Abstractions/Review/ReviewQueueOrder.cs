namespace MediaFileClassifier.Infrastructure.Abstractions.Review;

/// <summary>
/// The order of the review queue (E08-S01). Ties on the import time are broken by item ID, so the order is total.
/// "Lowest confidence first" orders by the item's lowest AI confidence (E08-S05, D638).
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

    /// <summary>
    /// The lowest confidence first: items are ordered by their lowest AI confidence, ascending. Items with no scored AI
    /// value come after all scored items (D638); ties go to the newest import, then the larger item ID.
    /// </summary>
    LowestConfidenceFirst = 2,
}
