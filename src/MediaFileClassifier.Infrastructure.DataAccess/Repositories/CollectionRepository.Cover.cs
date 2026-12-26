using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// The cover part of the collection repository (E11-S03-T03).
/// </summary>
internal sealed partial class CollectionRepository
{
    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Id<Collection>, CollectionCover>> GetCoversAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyDictionary<Id<Collection>, CollectionCover>>(
            async (db, token) =>
            {
                var collections = await db.Collections.AsNoTracking()
                    .Select(collection => new
                    {
                        collection.Id,

                        // The picture stands for a pinned RAW file that is hidden behind it (E03-S08-T06).
                        CoverItemId = db.ItemPairs.Where(pair => pair.ItemId == collection.CoverItemId).Select(pair => (Id<MediaItem>?)pair.MainItemId).FirstOrDefault() ?? collection.CoverItemId,
                        collection.CoverFile,
                    })
                    .ToListAsync(token)
                    .ConfigureAwait(false);
                var covers = new Dictionary<Id<Collection>, CollectionCover>();
                foreach (var collection in collections.Where(collection => collection.CoverFile is not null))
                {
                    covers[collection.Id] = new CollectionCover(collection.CoverFile, null, null, IsPinned: false);
                }

                // The members in manual order that aren't Excluded or hidden; the first of each collection is its default cover. A
                // collection's pinned item wins while it is still among them.
                var live = from membership in db.CollectionMemberships
                           join item in db.MediaItems.WithoutHidden(db) on membership.ItemId equals item.Id
                           where item.Status != MediaItemStatus.Excluded
                           select new { membership.CollectionId, membership.Position, ItemId = item.Id, item.FileModifiedAt };
                var firstPositions = from member in live
                                     group member by member.CollectionId into members
                                     select new { CollectionId = members.Key, Position = members.Min(member => member.Position) };
                var firsts = await (
                        from member in live
                        join first in firstPositions on new { member.CollectionId, member.Position } equals new { first.CollectionId, first.Position }
                        select member)
                    .ToListAsync(token)
                    .ConfigureAwait(false);
                foreach (var group in firsts.GroupBy(member => member.CollectionId))
                {
                    // A custom image keeps the first item as its fallback, for when its file is missing (e.g. after a restored backup).
                    var first = group.OrderBy(member => member.ItemId).First();
                    covers[group.Key] = new CollectionCover(covers.TryGetValue(group.Key, out var custom) ? custom.CustomFile : null, first.ItemId, first.FileModifiedAt, IsPinned: false);
                }

                var pinnedIds = collections.Where(collection => collection.CoverFile is null && collection.CoverItemId is not null)
                    .Select(collection => collection.CoverItemId!.Value)
                    .Distinct()
                    .ToList();
                if (pinnedIds.Count > 0)
                {
                    var pinned = await live.Where(member => pinnedIds.Contains(member.ItemId)).ToListAsync(token).ConfigureAwait(false);
                    foreach (var collection in collections.Where(collection => collection.CoverFile is null && collection.CoverItemId is not null))
                    {
                        if (pinned.Find(member => member.CollectionId == collection.Id && member.ItemId == collection.CoverItemId) is { } pin)
                        {
                            covers[collection.Id] = new CollectionCover(null, pin.ItemId, pin.FileModifiedAt, IsPinned: true);
                        }
                    }
                }

                return covers;
            },
            cancellationToken);

    /// <inheritdoc />
    public async Task<bool> SetCoverItemAsync(Id<Collection> id, Id<MediaItem> itemId, CancellationToken cancellationToken = default)
    {
        var done = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await db.Collections.SingleOrDefaultAsync(collection => collection.Id == id, token).ConfigureAwait(false) is not { } collection
                    || !await db.CollectionMemberships.AnyAsync(membership => membership.CollectionId == id && membership.ItemId == itemId, token).ConfigureAwait(false))
                {
                    return false;
                }

                collection.SetCoverItem(itemId);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (done)
        {
            RaiseChanged();
        }

        return done;
    }

    /// <inheritdoc />
    public async Task<bool> SetCoverFileAsync(Id<Collection> id, string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var done = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await db.Collections.SingleOrDefaultAsync(collection => collection.Id == id, token).ConfigureAwait(false) is not { } collection)
                {
                    return false;
                }

                collection.SetCoverFile(fileName);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (done)
        {
            RaiseChanged();
        }

        return done;
    }

    /// <inheritdoc />
    public async Task<bool> ResetCoverAsync(Id<Collection> id, CancellationToken cancellationToken = default)
    {
        var done = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await db.Collections.SingleOrDefaultAsync(collection => collection.Id == id, token).ConfigureAwait(false) is not { } collection)
                {
                    return false;
                }

                collection.ResetCover();
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (done)
        {
            RaiseChanged();
        }

        return done;
    }

    /// <inheritdoc />
    public Task<IReadOnlySet<string>> GetCoverFilesAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlySet<string>>(
            async (db, token) => (await db.Collections.AsNoTracking()
                .Where(collection => collection.CoverFile != null)
                .Select(collection => collection.CoverFile!)
                .ToListAsync(token)
                .ConfigureAwait(false)).ToHashSet(StringComparer.OrdinalIgnoreCase),
            cancellationToken);
}
