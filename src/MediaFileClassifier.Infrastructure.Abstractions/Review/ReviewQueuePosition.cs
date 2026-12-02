using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Abstractions.Review;

/// <summary>
/// An item's place in the review queue: its sort key. Pass it back as the "after" cursor to get the items that follow,
/// e.g. on Skip (D021). It stays valid when the item itself leaves the queue.
/// </summary>
/// <param name="ItemId">The item.</param>
/// <param name="ImportedAt">When the item was imported.</param>
/// <param name="Confidence">The item's stored lowest confidence, filled in by the queue for
/// <see cref="ReviewQueueOrder.LowestConfidenceFirst"/> so the cursor stays exact when the item is deleted or re-scored;
/// <c>null</c> in the other orders and in positions made by <see cref="Of"/>, where the queue looks it up.</param>
public sealed record ReviewQueuePosition(Id<MediaItem> ItemId, DateTimeOffset ImportedAt, double? Confidence = null)
{
    /// <summary>
    /// Gets the position of an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>Its position.</returns>
    public static ReviewQueuePosition Of(MediaItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        return new ReviewQueuePosition(item.Id, item.ImportedAt);
    }
}
