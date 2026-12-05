using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// What a collection shows as its cover (E11-S03): a stored custom image, or an item's thumbnail.
/// </summary>
/// <param name="CustomFile">The file name of the custom image in the library's covers folder, or <see langword="null"/>.</param>
/// <param name="ItemId">The item whose thumbnail is shown when there is no custom image, or when its file is missing.</param>
/// <param name="ItemFileModifiedAt">When the item's file last changed, which versions its thumbnails.</param>
/// <param name="IsPinned">Whether the user pinned the item; otherwise it is the first item in manual order.</param>
public sealed record CollectionCover(string? CustomFile, Id<MediaItem>? ItemId, DateTimeOffset? ItemFileModifiedAt, bool IsPinned);
