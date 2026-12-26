using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// The collections of an open library and their memberships (E11-S02). Collections only group items: no operation here
/// changes, removes or deletes an item or its file. Memberships stay while their item is missing or Excluded; only
/// forgetting the item deletes them.
/// </summary>
public interface ICollectionRepository
{
    /// <summary>
    /// Raised after a write through this repository that changed collections or memberships has committed, on a
    /// thread-pool thread. Item changes made elsewhere aren't reported here: forgetting an item drops its memberships
    /// and cover by cascade, and excluding or restoring one changes the counts, so a view of the counts also follows
    /// the item changes.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Gets every collection with its item counts.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The collections, in no particular order.</returns>
    Task<IReadOnlyList<CollectionSummary>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a collection.
    /// </summary>
    /// <param name="id">The collection's ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The collection, or <see langword="null"/> if there's none with the ID.</returns>
    Task<Collection?> GetAsync(Id<Collection> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a collection, unless a sibling (a collection with the same parent) has the same name, ignoring case.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Its parent doesn't exist.</exception>
    /// <param name="collection">The new collection.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it was added; <see langword="false"/> when the name is taken.</returns>
    Task<bool> AddAsync(Collection collection, CancellationToken cancellationToken = default);

    /// <summary>
    /// Renames a collection, unless a sibling has the new name, ignoring case. Changing only the case of its own name is allowed.
    /// </summary>
    /// <param name="id">The collection's ID.</param>
    /// <param name="name">The new name; it must pass <see cref="Collection.CheckName"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What happened.</returns>
    Task<CollectionRenameOutcome> RenameAsync(Id<Collection> id, string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a collection and its memberships. Its items and their files are kept.
    /// </summary>
    /// <param name="id">The collection's ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it existed.</returns>
    /// <exception cref="InvalidOperationException">The collection has sub-collections: the overload with
    /// <see cref="SubCollectionsOnDelete"/> decides what happens to them.</exception>
    Task<bool> DeleteAsync(Id<Collection> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds items to collections, each at the end of its collection's manual order in the order given. Memberships that
    /// exist already, and pairs whose collection or item doesn't exist, are skipped.
    /// </summary>
    /// <param name="memberships">The collection and item pairs.</param>
    /// <param name="now">The time they're added.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The memberships added.</returns>
    Task<IReadOnlyList<CollectionMembership>> AddMembershipsAsync(IReadOnlyList<MembershipKey> memberships, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes items from collections. Pairs that aren't members are skipped.
    /// </summary>
    /// <param name="memberships">The collection and item pairs.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The memberships removed.</returns>
    Task<IReadOnlyList<MembershipKey>> RemoveMembershipsAsync(IReadOnlyList<MembershipKey> memberships, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves items within a collection's manual order (E11-S03-T02): to just before another item, or to the end. The moved
    /// items keep their order among themselves. Only the moved items are written unless there is no room between their new
    /// neighbours, which numbers the whole collection afresh.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="moved">The items to move; those not in the collection are ignored.</param>
    /// <param name="before">The item they go in front of, or <see langword="null"/> for the end.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The collection's order before the move, to undo it with <see cref="SetOrderAsync"/>, or
    /// <see langword="null"/> when nothing moved.</returns>
    Task<IReadOnlyList<Id<MediaItem>>?> MoveInOrderAsync(Id<Collection> id, IReadOnlyList<Id<MediaItem>> moved, Id<MediaItem>? before, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives an item the place another one has in the manual order of collections (MFC-675): the two files of a pair share
    /// one place, since only one of them is shown. Collections that don't have both items are skipped.
    /// </summary>
    /// <param name="collectionIds">The collections.</param>
    /// <param name="itemId">The item to place.</param>
    /// <param name="placeOf">The item whose place it gets.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The task.</returns>
    Task SharePlaceAsync(IReadOnlyCollection<Id<Collection>> collectionIds, Id<MediaItem> itemId, Id<MediaItem> placeOf, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts a collection's items in an order, e.g. to undo a move. Items not listed follow the listed ones in their order.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="order">The items in the wanted order.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> if the order changed.</returns>
    Task<bool> SetOrderAsync(Id<Collection> id, IReadOnlyList<Id<MediaItem>> order, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the collection memberships of items, e.g. for the details panel or a duplicate merge.
    /// </summary>
    /// <param name="itemIds">The items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Their memberships.</returns>
    Task<IReadOnlyList<CollectionMembership>> GetMembershipsAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the direct sub-collections of a collection, or the top-level collections (E11-S04).
    /// </summary>
    /// <param name="parentId">The parent, or <see langword="null"/> for the top level.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The children, in no particular order.</returns>
    Task<IReadOnlyList<Collection>> GetChildrenAsync(Id<Collection>? parentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets every collection below a collection, at any depth (E11-S04).
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Its descendants, not the collection itself, in no particular order; empty if it has none or doesn't exist.</returns>
    Task<IReadOnlyList<Id<Collection>>> GetDescendantIdsAsync(Id<Collection> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the path to a collection: its top-level ancestor first, the collection itself last (E11-S04), e.g. for the
    /// tooltip "Trips / Japan 2025 / Tokyo" or to expand its ancestors in the tree.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The path; empty if the collection doesn't exist.</returns>
    Task<IReadOnlyList<Collection>> GetPathAsync(Id<Collection> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts, for every collection, the items in it or in any of its descendants, each item once (E11-S04). Like
    /// <see cref="CollectionSummary.ItemCount"/>, the counts leave out Excluded items and include missing ones.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The counts by collection; a collection with no such items isn't listed.</returns>
    Task<IReadOnlyDictionary<Id<Collection>, int>> GetTotalItemCountsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the memberships of a collection and, optionally, of all its descendants (E11-S04), e.g. to show a parent with
    /// its sub-collections. An item in several of them has a membership in each.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="includeSubCollections">Whether to include its descendants' memberships.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The memberships, in no particular order; empty if the collection doesn't exist.</returns>
    Task<IReadOnlyList<CollectionMembership>> GetMembershipsAsync(Id<Collection> id, bool includeSubCollections, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a collection under another parent, or to the top level (E11-S04). It can't move into itself or one of its
    /// descendants, nor next to a collection with the same name, ignoring case. Its items, cover and order don't change.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="parentId">The new parent, or <see langword="null"/> for the top level.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What happened; nothing changes unless it's <see cref="CollectionMoveOutcome.Moved"/>.</returns>
    Task<CollectionMoveOutcome> MoveAsync(Id<Collection> id, Id<Collection>? parentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets whether opening a collection shows its sub-collections' items too (E11-S04).
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="include">Whether to include them.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether the collection exists.</returns>
    Task<bool> SetIncludeSubCollectionsAsync(Id<Collection> id, bool include, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a collection and its memberships, and moves its sub-collections up a level or deletes them with their
    /// memberships too (E11-S04). Items and their files are never touched: they stay in the library and in their other
    /// collections.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="subCollections">What happens to its sub-collections; it doesn't matter when it has none.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was deleted, moved and renamed.</returns>
    Task<CollectionDeleteResult> DeleteAsync(Id<Collection> id, SubCollectionsOnDelete subCollections, CancellationToken cancellationToken = default);

    /// <summary>
    /// Works out what every collection shows as its cover (E11-S03): the custom image, else the pinned item while it is
    /// still in the collection, else the first item in manual order. Excluded items never are the cover.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The covers by collection; a collection with nothing to show isn't listed.</returns>
    Task<IReadOnlyDictionary<Id<Collection>, CollectionCover>> GetCoversAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Pins an item as a collection's cover, replacing a custom image. The item must be in the collection.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="itemId">The item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="false"/> if the collection doesn't exist or doesn't hold the item.</returns>
    Task<bool> SetCoverItemAsync(Id<Collection> id, Id<MediaItem> itemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes a stored image a collection's cover, replacing a pinned item. The caller deletes the file of a cover it replaced.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="fileName">The image's file name in the library's covers folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether the collection exists.</returns>
    Task<bool> SetCoverFileAsync(Id<Collection> id, string fileName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Goes back to the default cover (the first item) for a collection.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether the collection exists.</returns>
    Task<bool> ResetCoverAsync(Id<Collection> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the file names of all custom covers in use, e.g. to delete the stored images nothing refers to.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The file names.</returns>
    Task<IReadOnlySet<string>> GetCoverFilesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// A collection with its counts.
/// </summary>
/// <param name="Id">The collection's ID.</param>
/// <param name="Name">Its name.</param>
/// <param name="ParentId">Its parent, or <see langword="null"/> for a top-level collection (E11-S04).</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="CoverItemId">The chosen cover item (E11-S03), or <see langword="null"/>.</param>
/// <param name="ItemCount">Its items that aren't Excluded, missing ones included (D024: Excluded items stop appearing in collections).</param>
/// <param name="LastUsedAt">When an item was last added to it, or when it was created if that's later: the order of the
/// recent collections in "Add to collection".</param>
public sealed record CollectionSummary(
    Id<Collection> Id,
    string Name,
    Id<Collection>? ParentId,
    DateTimeOffset CreatedAt,
    Id<MediaItem>? CoverItemId,
    int ItemCount,
    DateTimeOffset LastUsedAt)
{
    /// <summary>
    /// Gets a value indicating whether opening the collection shows its sub-collections' items too (E11-S04).
    /// </summary>
    public bool IncludeSubCollections { get; init; } = true;
}

/// <summary>
/// A collection and an item: a membership, existing or not.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="ItemId">The item.</param>
public readonly record struct MembershipKey(Id<Collection> CollectionId, Id<MediaItem> ItemId);

/// <summary>
/// The outcome of renaming a collection.
/// </summary>
public enum CollectionRenameOutcome
{
    /// <summary>The collection was renamed, or already had the name.</summary>
    Renamed,

    /// <summary>There's no collection with the ID.</summary>
    NotFound,

    /// <summary>A sibling collection has the name, ignoring case.</summary>
    NameTaken,
}
