using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

/// <summary>
/// A part of the edit history, as far as it concerns one folder.
/// </summary>
/// <param name="Items">The changed items, each with the fields and tags that changed.</param>
/// <param name="Position">The ID of the last change this part covers; the next part starts after it.</param>
/// <param name="IsLast">Whether the history has no later changes.</param>
/// <param name="HasGap">
/// Whether changes are missing from this part because the history was cleared or pruned, so other items may have changed too.
/// </param>
public sealed record SidecarChanges(IReadOnlyDictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>> Items, long Position, bool IsLast, bool HasGap);
