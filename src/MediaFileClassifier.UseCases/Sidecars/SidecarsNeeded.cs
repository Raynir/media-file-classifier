using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;
using MediatR;

namespace MediaFileClassifier.UseCases.Sidecars;

/// <summary>
/// Published when items need a sidecar at their place although their metadata didn't change, so the edit history doesn't
/// name them: a RAW file was paired with a picture or shown on its own again, a file was moved or renamed outside the app or
/// came back, or folders were merged or are online again, then without items (E07-S10-T03).
/// </summary>
/// <param name="ItemIds">The items.</param>
public sealed record SidecarsNeeded(IReadOnlyList<Id<MediaItem>> ItemIds) : INotification
{
    /// <summary>
    /// Gets the fields and tags an item's sidecar may have although the item's own history doesn't name them: those of the
    /// picture a RAW file was paired with.
    /// </summary>
    public IReadOnlyDictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>> Foreign { get; init; } = new Dictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>();
}
