using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Stores collections and their memberships (E11-S02) and their tree (E11-S04, in the other part of this class). Name and
/// cycle checks run inside the writer transaction, so two sibling collections with the same name can't both be added and
/// two moves can't make a loop. Nothing here writes to <c>media_item</c>.
/// </summary>
/// <param name="connections">Connection factory of the library.</param>
/// <param name="writer">Writer of the library.</param>
/// <param name="logger">Logs listeners of <see cref="Changed"/> that fail.</param>
internal sealed partial class CollectionRepository(
    LibraryConnectionFactory connections,
    LibraryWriter writer,
    ILogger<CollectionRepository> logger) : ICollectionRepository
{
    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public Task<IReadOnlyList<CollectionSummary>> GetAllAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<CollectionSummary>>(
            async (db, token) =>
            {
                var collections = await db.Collections.AsNoTracking().ToListAsync(token).ConfigureAwait(false);
                var counts = await (
                        from membership in db.CollectionMemberships
                        join item in db.MediaItems.WithoutHidden(db) on membership.ItemId equals item.Id
                        where item.Status != MediaItemStatus.Excluded
                        group membership by membership.CollectionId into members
                        select new { CollectionId = members.Key, Count = members.Count() })
                    .ToDictionaryAsync(row => row.CollectionId, row => row.Count, token)
                    .ConfigureAwait(false);
                var lastAdded = await db.CollectionMemberships
                    .GroupBy(membership => membership.CollectionId)
                    .Select(members => new { CollectionId = members.Key, Last = members.Max(membership => membership.AddedAt) })
                    .ToDictionaryAsync(row => row.CollectionId, row => row.Last, token)
                    .ConfigureAwait(false);
                return
                [
                    .. collections.Select(collection => new CollectionSummary(
                        collection.Id,
                        collection.Name,
                        collection.ParentId,
                        collection.CreatedAt,
                        collection.CoverItemId,
                        counts.GetValueOrDefault(collection.Id),
                        lastAdded.TryGetValue(collection.Id, out var last) && last > collection.CreatedAt ? last : collection.CreatedAt)
                    {
                        IncludeSubCollections = collection.IncludeSubCollections,
                    }),
                ];
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<Collection?> GetAsync(Id<Collection> id, CancellationToken cancellationToken = default) =>
        connections.ReadAsync(
            (db, token) => db.Collections.AsNoTracking().SingleOrDefaultAsync(collection => collection.Id == id, token),
            cancellationToken);

    /// <inheritdoc />
    public async Task<bool> AddAsync(Collection collection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);

        var added = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (collection.ParentId is { } parentId
                    && !await db.Collections.AnyAsync(parent => parent.Id == parentId, token).ConfigureAwait(false))
                {
                    throw new KeyNotFoundException("The parent collection doesn't exist.");
                }

                if (await IsNameTakenAsync(db, collection.Name, collection.ParentId, collection.Id, token).ConfigureAwait(false))
                {
                    return false;
                }

                db.Collections.Add(collection);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (added)
        {
            RaiseChanged();
        }

        return added;
    }

    /// <inheritdoc />
    public async Task<CollectionRenameOutcome> RenameAsync(Id<Collection> id, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var outcome = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await db.Collections.SingleOrDefaultAsync(collection => collection.Id == id, token).ConfigureAwait(false) is not { } collection)
                {
                    return CollectionRenameOutcome.NotFound;
                }

                if (await IsNameTakenAsync(db, name, collection.ParentId, id, token).ConfigureAwait(false))
                {
                    return CollectionRenameOutcome.NameTaken;
                }

                collection.Rename(name);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CollectionRenameOutcome.Renamed;
            },
            cancellationToken).ConfigureAwait(false);
        if (outcome == CollectionRenameOutcome.Renamed)
        {
            RaiseChanged();
        }

        return outcome;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Id<Collection> id, CancellationToken cancellationToken = default)
    {
        var deleted = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await db.Collections.AnyAsync(collection => collection.ParentId == id, token).ConfigureAwait(false))
                {
                    throw new InvalidOperationException("A collection with sub-collections can't be deleted until they're moved or deleted.");
                }

                // The foreign key cascades too; deleting the memberships here doesn't rely on it. Items aren't touched.
                await db.CollectionMemberships.Where(membership => membership.CollectionId == id).ExecuteDeleteAsync(token).ConfigureAwait(false);
                return await db.Collections.Where(collection => collection.Id == id).ExecuteDeleteAsync(token).ConfigureAwait(false) > 0;
            },
            cancellationToken).ConfigureAwait(false);
        if (deleted)
        {
            RaiseChanged();
        }

        return deleted;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CollectionMembership>> AddMembershipsAsync(
        IReadOnlyList<MembershipKey> memberships,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(memberships);
        var wanted = memberships.Distinct().ToList();
        if (wanted.Count == 0)
        {
            return [];
        }

        var added = await writer.ExecuteAsync<IReadOnlyList<CollectionMembership>>(
            async (db, token) =>
            {
                List<Id<Collection>> collectionIds = [.. wanted.Select(key => key.CollectionId).Distinct()];
                List<Id<MediaItem>> itemIds = [.. wanted.Select(key => key.ItemId).Distinct()];
                var collections = (await db.Collections
                        .Where(collection => collectionIds.Contains(collection.Id))
                        .Select(collection => collection.Id)
                        .ToListAsync(token).ConfigureAwait(false))
                    .ToHashSet();
                var items = (await db.MediaItems
                        .Where(item => itemIds.Contains(item.Id))
                        .Select(item => item.Id)
                        .ToListAsync(token).ConfigureAwait(false))
                    .ToHashSet();
                var existing = (await db.CollectionMemberships
                        .Where(membership => collectionIds.Contains(membership.CollectionId) && itemIds.Contains(membership.ItemId))
                        .Select(membership => new { membership.CollectionId, membership.ItemId })
                        .ToListAsync(token).ConfigureAwait(false))
                    .Select(row => new MembershipKey(row.CollectionId, row.ItemId))
                    .ToHashSet();
                var next = await db.CollectionMemberships
                    .Where(membership => collectionIds.Contains(membership.CollectionId))
                    .GroupBy(membership => membership.CollectionId)
                    .Select(members => new { CollectionId = members.Key, Last = members.Max(membership => membership.Position) })
                    .ToDictionaryAsync(row => row.CollectionId, row => row.Last + ManualOrder.Step, token)
                    .ConfigureAwait(false);

                List<CollectionMembership> rows = [];
                foreach (var key in wanted)
                {
                    if (!collections.Contains(key.CollectionId) || !items.Contains(key.ItemId) || existing.Contains(key))
                    {
                        continue;
                    }

                    var position = next.GetValueOrDefault(key.CollectionId);
                    next[key.CollectionId] = position + ManualOrder.Step;
                    rows.Add(new CollectionMembership(key.CollectionId, key.ItemId, now, position));
                }

                if (rows.Count > 0)
                {
                    db.CollectionMemberships.AddRange(rows);
                    await db.SaveChangesAsync(token).ConfigureAwait(false);
                }

                return rows;
            },
            cancellationToken).ConfigureAwait(false);
        if (added.Count > 0)
        {
            RaiseChanged();
        }

        return added;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Id<MediaItem>>?> MoveInOrderAsync(
        Id<Collection> id,
        IReadOnlyList<Id<MediaItem>> moved,
        Id<MediaItem>? before,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(moved);
        if (moved.Count == 0)
        {
            return null;
        }

        var previous = await writer.ExecuteAsync<IReadOnlyList<Id<MediaItem>>?>(
            async (db, token) =>
            {
                var ordered = await ReadOrderAsync(db, id, token).ConfigureAwait(false);
                if (ManualOrder.Move(ordered, moved, before) is not { } writes)
                {
                    return null;
                }

                await WritePositionsAsync(db, id, writes, token).ConfigureAwait(false);
                return [.. ordered.Select(entry => entry.Key)];
            },
            cancellationToken).ConfigureAwait(false);
        if (previous is not null)
        {
            RaiseChanged();
        }

        return previous;
    }

    /// <inheritdoc />
    public async Task<bool> SetOrderAsync(Id<Collection> id, IReadOnlyList<Id<MediaItem>> order, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);

        var changed = await writer.ExecuteAsync(
            async (db, token) =>
            {
                var ordered = await ReadOrderAsync(db, id, token).ConfigureAwait(false);
                var members = ordered.Select(entry => entry.Key).ToHashSet();
                var listed = order.Where(members.Contains).Distinct().ToList();
                var listedSet = listed.ToHashSet();

                // A file that joined its pair since the order was saved has the place of the other file, and stays next to it.
                var places = ordered.Where(entry => listedSet.Contains(entry.Key)).GroupBy(entry => entry.Value).ToDictionary(group => group.Key, group => group.First().Key);
                var unlisted = ordered.Where(entry => !listedSet.Contains(entry.Key)).ToList();
                var beside = unlisted.Where(entry => places.ContainsKey(entry.Value)).ToLookup(entry => places[entry.Value], entry => entry.Key);
                var writes = ManualOrder.Renumber(
                    [.. listed.SelectMany(item => beside[item].Prepend(item)), .. unlisted.Where(entry => !places.ContainsKey(entry.Value)).Select(entry => entry.Key)],
                    ordered);
                await WritePositionsAsync(db, id, writes, token).ConfigureAwait(false);
                return writes.Count > 0;
            },
            cancellationToken).ConfigureAwait(false);
        if (changed)
        {
            RaiseChanged();
        }

        return changed;
    }

    /// <inheritdoc />
    public async Task SharePlaceAsync(IReadOnlyCollection<Id<Collection>> collectionIds, Id<MediaItem> itemId, Id<MediaItem> placeOf, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collectionIds);
        if (collectionIds.Count == 0)
        {
            return;
        }

        List<Id<Collection>> ids = [.. collectionIds];
        var moved = await writer.ExecuteAsync(
            async (db, token) =>
            {
                var places = await db.CollectionMemberships
                    .Where(membership => ids.Contains(membership.CollectionId) && membership.ItemId == placeOf)
                    .Select(membership => new { membership.CollectionId, membership.Position })
                    .ToListAsync(token).ConfigureAwait(false);
                foreach (var place in places)
                {
                    await WritePositionsAsync(db, place.CollectionId, [new(itemId, place.Position)], token).ConfigureAwait(false);
                }

                return places.Count > 0;
            },
            cancellationToken).ConfigureAwait(false);
        if (moved)
        {
            RaiseChanged();
        }
    }

    // The collection's own members in manual order. Equal positions, which only the files of a pair have, break
    // as in the grid (SearchSql).
    private static async Task<List<KeyValuePair<Id<MediaItem>, long>>> ReadOrderAsync(LibraryDbContext db, Id<Collection> id, CancellationToken token) =>
        [.. (await db.CollectionMemberships
                .Where(membership => membership.CollectionId == id)
                .Join(db.MediaItems, membership => membership.ItemId, item => item.Id, (membership, item) => new { membership.ItemId, membership.Position, item.ImportedAt })
                .OrderBy(row => row.Position).ThenByDescending(row => row.ImportedAt).ThenBy(row => row.ItemId)
                .ToListAsync(token).ConfigureAwait(false))
            .Select(row => new KeyValuePair<Id<MediaItem>, long>(row.ItemId, row.Position))];

    private static async Task WritePositionsAsync(LibraryDbContext db, Id<Collection> id, IReadOnlyList<KeyValuePair<Id<MediaItem>, long>> writes, CancellationToken token)
    {
        foreach (var (itemId, position) in writes)
        {
            await db.CollectionMemberships
                .Where(membership => membership.CollectionId == id && membership.ItemId == itemId)
                .ExecuteUpdateAsync(set => set.SetProperty(membership => membership.Position, position), token)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MembershipKey>> RemoveMembershipsAsync(IReadOnlyList<MembershipKey> memberships, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(memberships);
        var wanted = memberships.ToHashSet();
        if (wanted.Count == 0)
        {
            return [];
        }

        var removed = await writer.ExecuteAsync<IReadOnlyList<MembershipKey>>(
            async (db, token) =>
            {
                List<MembershipKey> done = [];
                foreach (var group in wanted.GroupBy(key => key.CollectionId))
                {
                    var collectionId = group.Key;
                    List<Id<MediaItem>> itemIds = [.. group.Select(key => key.ItemId)];
                    var members = db.CollectionMemberships.Where(membership => membership.CollectionId == collectionId && itemIds.Contains(membership.ItemId));
                    var found = await members.Select(membership => membership.ItemId).ToListAsync(token).ConfigureAwait(false);
                    if (found.Count > 0)
                    {
                        await members.ExecuteDeleteAsync(token).ConfigureAwait(false);

                        // A pinned cover that leaves the collection goes back to the default (E11-S03).
                        await db.Collections
                            .Where(collection => collection.Id == collectionId && collection.CoverItemId != null && itemIds.Contains(collection.CoverItemId.Value))
                            .ExecuteUpdateAsync(set => set.SetProperty(collection => collection.CoverItemId, (Id<MediaItem>?)null), token)
                            .ConfigureAwait(false);
                        done.AddRange(found.Select(itemId => new MembershipKey(collectionId, itemId)));
                    }
                }

                return done;
            },
            cancellationToken).ConfigureAwait(false);
        if (removed.Count > 0)
        {
            RaiseChanged();
        }

        return removed;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<CollectionMembership>> GetMembershipsAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<CollectionMembership>>([]);
        }

        List<Id<MediaItem>> ids = [.. itemIds.Distinct()];
        return connections.ReadAsync<IReadOnlyList<CollectionMembership>>(
            async (db, token) => await db.CollectionMemberships.AsNoTracking()
                .Where(membership => ids.Contains(membership.ItemId))
                .ToListAsync(token)
                .ConfigureAwait(false),
            cancellationToken);
    }

    /// <summary>
    /// Tells whether a sibling of a collection has a name, ignoring case. Collections are few, so the siblings' names are
    /// compared here rather than in SQL, whose <c>lower()</c> only knows ASCII.
    /// </summary>
    private static async Task<bool> IsNameTakenAsync(LibraryDbContext db, string name, Id<Collection>? parentId, Id<Collection> self, CancellationToken cancellationToken)
    {
        var siblings = await db.Collections
            .Where(collection => collection.ParentId == parentId && collection.Id != self)
            .Select(collection => collection.Name)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return siblings.Any(sibling => Collection.IsSameName(sibling, name));
    }

    /// <summary>
    /// Raises <see cref="Changed"/>, also after a library package merge, which writes the table itself.
    /// </summary>
    internal void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not OperationCanceledException)
        {
            LogListenerFailed(exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A listener of the collections failed")]
    private partial void LogListenerFailed(Exception exception);
}
