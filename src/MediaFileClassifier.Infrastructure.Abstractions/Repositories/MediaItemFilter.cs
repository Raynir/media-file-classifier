using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// Which items the media browser shows (E13-S02): the scope of the selected navigation entry. Items Excluded by
/// their folder's rules or by the user are never shown (D048, D024).
/// </summary>
public sealed record MediaItemFilter
{
    /// <summary>
    /// Gets the filter for every item of the library.
    /// </summary>
    public static MediaItemFilter All { get; } = new();

    /// <summary>
    /// Gets the folder to show, or <c>null</c> for every folder.
    /// </summary>
    public Id<IndexedFolder>? FolderId { get; init; }

    /// <summary>
    /// Gets the subfolder of <see cref="FolderId"/> to show, with <c>/</c> separators, including everything inside it;
    /// <c>null</c> or empty for the whole folder.
    /// </summary>
    public string? Subfolder { get; init; }

    /// <summary>
    /// Gets the earliest import time to show, e.g. for Recently imported (D053), or <c>null</c>.
    /// </summary>
    public DateTimeOffset? ImportedSince { get; init; }

    /// <summary>
    /// Gets the status to show, e.g. <see cref="MediaItemStatus.Missing"/> for the missing items filter (E02-S04-T04),
    /// or <c>null</c> for every status but Excluded.
    /// </summary>
    public MediaItemStatus? Status { get; init; }

    /// <summary>
    /// Gets whether to show only favorites (<c>true</c>), only items that are not favorites (<c>false</c>), or both
    /// (<c>null</c>), e.g. for the Favorites entry of the navigation panel (E11-S01).
    /// </summary>
    public bool? IsFavorite { get; init; }

    /// <summary>
    /// Gets the collection whose members to show (E11-S02), Missing and Offline ones included, or <c>null</c> for any.
    /// </summary>
    public Id<Collection>? CollectionId { get; init; }

    /// <summary>
    /// Gets a value indicating whether <see cref="CollectionId"/> also shows the items of the collection's sub-collections,
    /// at any depth, each item once (E11-S04). Only matters with <see cref="CollectionId"/>.
    /// </summary>
    public bool IncludeSubCollections { get; init; }
}
