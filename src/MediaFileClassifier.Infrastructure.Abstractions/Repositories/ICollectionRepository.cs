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
    /// <exception cref="InvalidOperationException">The collection has sub-collections (nesting, E11-S04), which decide first.</exception>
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
    /// Gets the collection memberships of items, e.g. for the details panel or a duplicate merge.
    /// </summary>
    /// <param name="itemIds">The items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Their memberships.</returns>
    Task<IReadOnlyList<CollectionMembership>> GetMembershipsAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// A collection with its counts.
/// </summary>
/// <param name="Id">The collection's ID.</param>
/// <param name="Name">Its name.</param>
/// <param name="ParentId">Its parent; always <see langword="null"/> until nesting (E11-S04).</param>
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
    DateTimeOffset LastUsedAt);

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
