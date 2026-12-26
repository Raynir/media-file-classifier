using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// What the pair of a queued RAW file is and should be.
/// </summary>
/// <param name="ItemId">The RAW file's item.</param>
/// <param name="OldMainId">The item it is hidden behind now, or <c>null</c>.</param>
/// <param name="NewMainId">The item it should be hidden behind, or <c>null</c>.</param>
public sealed record ItemPairChange(Id<MediaItem> ItemId, Id<MediaItem>? OldMainId, Id<MediaItem>? NewMainId)
{
    /// <summary>
    /// Gets a value indicating whether the pair changes.
    /// </summary>
    public bool IsChanged => OldMainId != NewMainId;
}
