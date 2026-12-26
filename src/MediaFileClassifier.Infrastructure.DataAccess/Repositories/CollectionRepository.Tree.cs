using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// The collection tree (E11-S04): nesting through <c>collection.parent_id</c>, read with SQLite recursive CTEs. The CTEs
/// use <c>UNION</c>, not <c>UNION ALL</c>, so they end even if a damaged database held a loop, which no write here makes.
/// </summary>
internal sealed partial class CollectionRepository
{
    /// <inheritdoc />
    public Task<IReadOnlyList<Collection>> GetChildrenAsync(Id<Collection>? parentId, CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<Collection>>(
            async (db, token) => await db.Collections.AsNoTracking()
                .Where(collection => collection.ParentId == parentId)
                .ToListAsync(token)
                .ConfigureAwait(false),
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<Id<Collection>>> GetDescendantIdsAsync(Id<Collection> id, CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<Id<Collection>>>(
            async (db, token) => [.. (await GetSubtreeIdsAsync(db, id, token).ConfigureAwait(false)).Where(subtreeId => subtreeId != id)],
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<Collection>> GetPathAsync(Id<Collection> id, CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<Collection>>(
            async (db, token) =>
            {
                var ids = await GetAncestorIdsAsync(db, id, token).ConfigureAwait(false);
                var collections = await db.Collections.AsNoTracking()
                    .Where(collection => ids.Contains(collection.Id))
                    .ToDictionaryAsync(collection => collection.Id, token)
                    .ConfigureAwait(false);

                // Walks up from the collection; the seen set stops at a loop in a damaged database.
                List<Collection> path = [];
                HashSet<Id<Collection>> seen = [];
                Id<Collection>? current = id;
                while (current is { } currentId && seen.Add(currentId) && collections.TryGetValue(currentId, out var collection))
                {
                    path.Add(collection);
                    current = collection.ParentId;
                }

                path.Reverse();
                return path;
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Id<Collection>, int>> GetTotalItemCountsAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyDictionary<Id<Collection>, int>>(
            async (db, token) =>
            {
                // Pairs every collection with itself and each of its descendants, then counts the distinct items of each
                // collection's pairs, so an item in a parent and a child, or in two children, counts once.
                var rows = await db.Database
                    .SqlQuery<TotalItemCountRow>(
                        $"""
                        WITH RECURSIVE "tree"("ancestor_id", "id") AS (
                            SELECT "id", "id" FROM "collection"
                            UNION
                            SELECT t."ancestor_id", c."id" FROM "collection" c JOIN "tree" t ON c."parent_id" = t."id")
                        SELECT t."ancestor_id" AS "CollectionId", count(DISTINCT m."item_id") AS "Count"
                        FROM "tree" t
                        JOIN "collection_membership" m ON m."collection_id" = t."id"
                        JOIN "media_item" i ON i."id" = m."item_id"
                        WHERE i."status" <> {(int)MediaItemStatus.Excluded} AND NOT EXISTS (SELECT 1 FROM "item_pair" p WHERE p."item_id" = i."id")
                        GROUP BY t."ancestor_id"
                        """)
                    .ToListAsync(token)
                    .ConfigureAwait(false);
                return rows.ToDictionary(row => Id<Collection>.Parse(row.CollectionId), row => row.Count);
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<CollectionMembership>> GetMembershipsAsync(Id<Collection> id, bool includeSubCollections, CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<CollectionMembership>>(
            async (db, token) =>
            {
                List<Id<Collection>> ids = includeSubCollections ? await GetSubtreeIdsAsync(db, id, token).ConfigureAwait(false) : [id];
                return await db.CollectionMemberships.AsNoTracking()
                    .Where(membership => ids.Contains(membership.CollectionId))
                    .ToListAsync(token)
                    .ConfigureAwait(false);
            },
            cancellationToken);

    /// <inheritdoc />
    public async Task<CollectionMoveOutcome> MoveAsync(Id<Collection> id, Id<Collection>? parentId, CancellationToken cancellationToken = default)
    {
        var outcome = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await db.Collections.SingleOrDefaultAsync(collection => collection.Id == id, token).ConfigureAwait(false) is not { } collection)
                {
                    return CollectionMoveOutcome.NotFound;
                }

                if (collection.ParentId == parentId)
                {
                    return CollectionMoveOutcome.Unchanged;
                }

                if (parentId is { } target)
                {
                    if (target == id)
                    {
                        return CollectionMoveOutcome.Cycle;
                    }

                    if (!await db.Collections.AnyAsync(parent => parent.Id == target, token).ConfigureAwait(false))
                    {
                        return CollectionMoveOutcome.ParentNotFound;
                    }

                    // The target is a descendant exactly when the collection is among the target's ancestors.
                    if ((await GetAncestorIdsAsync(db, target, token).ConfigureAwait(false)).Contains(id))
                    {
                        return CollectionMoveOutcome.Cycle;
                    }
                }

                if (await IsNameTakenAsync(db, collection.Name, parentId, id, token).ConfigureAwait(false))
                {
                    return CollectionMoveOutcome.NameTaken;
                }

                collection.MoveTo(parentId);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CollectionMoveOutcome.Moved;
            },
            cancellationToken).ConfigureAwait(false);
        if (outcome == CollectionMoveOutcome.Moved)
        {
            RaiseChanged();
        }

        return outcome;
    }

    /// <inheritdoc />
    public async Task<bool> SetIncludeSubCollectionsAsync(Id<Collection> id, bool include, CancellationToken cancellationToken = default)
    {
        var (exists, changed) = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await db.Collections.SingleOrDefaultAsync(collection => collection.Id == id, token).ConfigureAwait(false) is not { } collection)
                {
                    return (false, false);
                }

                if (collection.IncludeSubCollections == include)
                {
                    return (true, false);
                }

                collection.SetIncludeSubCollections(include);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return (true, true);
            },
            cancellationToken).ConfigureAwait(false);
        if (changed)
        {
            RaiseChanged();
        }

        return exists;
    }

    /// <inheritdoc />
    public async Task<CollectionDeleteResult> DeleteAsync(Id<Collection> id, SubCollectionsOnDelete subCollections, CancellationToken cancellationToken = default)
    {
        var result = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await db.Collections.SingleOrDefaultAsync(collection => collection.Id == id, token).ConfigureAwait(false) is not { } collection)
                {
                    return CollectionDeleteResult.NotFound;
                }

                List<Id<Collection>> moved = [];
                List<CollectionRename> renamed = [];
                List<List<Id<Collection>>> levels;
                if (subCollections == SubCollectionsOnDelete.MoveUp)
                {
                    await MoveChildrenUpAsync(db, collection, moved, renamed, token).ConfigureAwait(false);
                    levels = [[id]];
                }
                else
                {
                    levels = await GetSubtreeLevelsAsync(db, id, token).ConfigureAwait(false);
                }

                List<Id<Collection>> deleted = [.. levels.SelectMany(level => level)];

                // The foreign key cascades too; deleting the memberships here doesn't rely on it. Items aren't touched.
                await db.CollectionMemberships.Where(membership => deleted.Contains(membership.CollectionId)).ExecuteDeleteAsync(token).ConfigureAwait(false);

                // parent_id is ON DELETE RESTRICT, which SQLite checks row by row, so the deepest level goes first.
                for (var depth = levels.Count - 1; depth >= 0; depth--)
                {
                    var level = levels[depth];
                    await db.Collections.Where(row => level.Contains(row.Id)).ExecuteDeleteAsync(token).ConfigureAwait(false);
                }

                return new CollectionDeleteResult(deleted, moved, renamed);
            },
            cancellationToken).ConfigureAwait(false);
        if (result.Deleted)
        {
            RaiseChanged();
        }

        return result;
    }

    /// <summary>
    /// Moves the children of a collection that is about to be deleted to its parent. Children whose names are free there
    /// keep them; the others get the first free numbered name, so a child never takes a name another child keeps. The
    /// deleted collection's own name counts as free.
    /// </summary>
    private static async Task MoveChildrenUpAsync(
        LibraryDbContext db,
        Collection collection,
        List<Id<Collection>> moved,
        List<CollectionRename> renamed,
        CancellationToken cancellationToken)
    {
        var children = await db.Collections.Where(child => child.ParentId == collection.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (children.Count == 0)
        {
            return;
        }

        var parentId = collection.ParentId;
        List<string> taken = await db.Collections
            .Where(sibling => sibling.ParentId == parentId && sibling.Id != collection.Id)
            .Select(sibling => sibling.Name)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        bool IsTaken(string name) => taken.Exists(other => Collection.IsSameName(other, name));

        List<Collection> clashing = [];
        foreach (var child in children)
        {
            if (IsTaken(child.Name))
            {
                clashing.Add(child);
            }
        }

        taken.AddRange(children.Except(clashing).Select(child => child.Name));
        foreach (var child in clashing.OrderBy(child => child.Name, StringComparer.Ordinal).ThenBy(child => child.CreatedAt))
        {
            var name = Collection.FindFreeName(child.Name, IsTaken);
            renamed.Add(new CollectionRename(child.Id, child.Name, name));
            child.Rename(name);
            taken.Add(name);
        }

        foreach (var child in children)
        {
            child.MoveTo(parentId);
            moved.Add(child.Id);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets a collection and its descendants by depth: the collection alone first, then its children, and so on.
    /// </summary>
    private static async Task<List<List<Id<Collection>>>> GetSubtreeLevelsAsync(LibraryDbContext db, Id<Collection> id, CancellationToken cancellationToken)
    {
        var ids = await GetSubtreeIdsAsync(db, id, cancellationToken).ConfigureAwait(false);
        var links = await db.Collections
            .Where(collection => ids.Contains(collection.Id) && collection.ParentId != null)
            .Select(collection => new { collection.Id, collection.ParentId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var children = links.ToLookup(link => link.ParentId!.Value, link => link.Id);

        List<List<Id<Collection>>> levels = [[id]];
        HashSet<Id<Collection>> seen = [id];
        while (true)
        {
            List<Id<Collection>> next = [.. levels[^1].SelectMany(parent => children[parent]).Where(seen.Add)];
            if (next.Count == 0)
            {
                return levels;
            }

            levels.Add(next);
        }
    }

    /// <summary>
    /// Gets a collection and all its descendants with a recursive CTE.
    /// </summary>
    /// <returns>The IDs, the collection's own included; empty if it doesn't exist.</returns>
    private static async Task<List<Id<Collection>>> GetSubtreeIdsAsync(LibraryDbContext db, Id<Collection> id, CancellationToken cancellationToken)
    {
        var ids = await db.Database
            .SqlQuery<string>(
                $"""
                WITH RECURSIVE "subtree"("id") AS (
                    SELECT "id" FROM "collection" WHERE "id" = {id.ToString()}
                    UNION
                    SELECT c."id" FROM "collection" c JOIN "subtree" s ON c."parent_id" = s."id")
                SELECT "id" AS "Value" FROM "subtree"
                """)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. ids.Select(Id<Collection>.Parse)];
    }

    /// <summary>
    /// Gets a collection and all its ancestors with a recursive CTE.
    /// </summary>
    /// <returns>The IDs, the collection's own included, in no particular order; empty if it doesn't exist.</returns>
    private static async Task<HashSet<Id<Collection>>> GetAncestorIdsAsync(LibraryDbContext db, Id<Collection> id, CancellationToken cancellationToken)
    {
        var ids = await db.Database
            .SqlQuery<string>(
                $"""
                WITH RECURSIVE "ancestor"("id", "parent_id") AS (
                    SELECT "id", "parent_id" FROM "collection" WHERE "id" = {id.ToString()}
                    UNION
                    SELECT c."id", c."parent_id" FROM "collection" c JOIN "ancestor" a ON c."id" = a."parent_id")
                SELECT "id" AS "Value" FROM "ancestor"
                """)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. ids.Select(Id<Collection>.Parse)];
    }

    private sealed record TotalItemCountRow(string CollectionId, int Count);
}
