using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// The outcome of moving a collection to another parent (E11-S04).
/// </summary>
public enum CollectionMoveOutcome
{
    /// <summary>The collection has the new parent now.</summary>
    Moved,

    /// <summary>The collection already had that parent; nothing changed.</summary>
    Unchanged,

    /// <summary>There's no collection with the ID.</summary>
    NotFound,

    /// <summary>The new parent doesn't exist.</summary>
    ParentNotFound,

    /// <summary>The new parent is the collection itself or one of its descendants.</summary>
    Cycle,

    /// <summary>A collection under the new parent has the same name, ignoring case.</summary>
    NameTaken,
}

/// <summary>
/// What happens to the sub-collections of a collection that is deleted (E11-S04). Items are never deleted either way.
/// </summary>
public enum SubCollectionsOnDelete
{
    /// <summary>The sub-collections move up one level, to the deleted collection's parent; a name taken there gets a
    /// number, such as "Italy 2024 (2)".</summary>
    MoveUp,

    /// <summary>The sub-collections and all their descendants are deleted too, with their memberships.</summary>
    Delete,
}

/// <summary>
/// A collection renamed because its name was taken at the level it moved up to.
/// </summary>
/// <param name="Id">The collection.</param>
/// <param name="OldName">Its name before.</param>
/// <param name="NewName">Its name now.</param>
public sealed record CollectionRename(Id<Collection> Id, string OldName, string NewName);

/// <summary>
/// The outcome of deleting a collection with <see cref="SubCollectionsOnDelete"/>.
/// </summary>
/// <param name="DeletedIds">The collections deleted: the collection first, then its descendants if they went too.
/// Empty when it didn't exist.</param>
/// <param name="MovedIds">The sub-collections moved up a level.</param>
/// <param name="Renamed">The moved sub-collections that got a numbered name.</param>
public sealed record CollectionDeleteResult(
    IReadOnlyList<Id<Collection>> DeletedIds,
    IReadOnlyList<Id<Collection>> MovedIds,
    IReadOnlyList<CollectionRename> Renamed)
{
    /// <summary>
    /// Gets the result when the collection doesn't exist.
    /// </summary>
    public static CollectionDeleteResult NotFound { get; } = new([], [], []);

    /// <summary>
    /// Gets a value indicating whether the collection existed and was deleted.
    /// </summary>
    public bool Deleted => DeletedIds.Count > 0;
}
