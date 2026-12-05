using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections;

/// <summary>
/// What changed in collections. One change can be several kinds, e.g. a collection created with items in it.
/// </summary>
[Flags]
public enum CollectionChange
{
    /// <summary>Collections were created, renamed, moved or deleted: the navigation panel and the menus list them anew.</summary>
    Collections = 1,

    /// <summary>Items were added to or removed from collections, or a move or include-sub-collections change altered which items a collection shows: counts, the details panel and collection scopes change.</summary>
    Memberships = 2,
}

/// <summary>
/// Published after a collections command changed something (E11-S02), so the navigation panel, the "Add to collection"
/// menu, the details panel and a search scoped to a collection can update.
/// </summary>
/// <remarks>Handlers run on the caller's thread, so UI handlers dispatch to the UI thread themselves.</remarks>
/// <param name="Change">What changed.</param>
/// <param name="CollectionIds">The collections affected; a deleted one is included.</param>
/// <param name="ItemIds">The items whose memberships changed, for <see cref="CollectionChange.Memberships"/>. Deleting a
/// collection doesn't list its items.</param>
public sealed record CollectionsChanged(
    CollectionChange Change,
    IReadOnlyList<Id<Collection>> CollectionIds,
    IReadOnlyList<Id<MediaItem>> ItemIds) : INotification;
