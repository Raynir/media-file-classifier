using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// <see cref="IItemPairRepository"/> over <c>item_pair</c> and its queue <c>item_pair_dirty</c>, which the triggers of
/// library schema 33 fill.
/// </summary>
/// <param name="connections">Reads the library.</param>
/// <param name="writer">Writes the library.</param>
/// <param name="items">Announces changed pairs: they show or hide items.</param>
internal sealed class ItemPairRepository(LibraryConnectionFactory connections, LibraryWriter writer, MediaItemRepository items) : IItemPairRepository
{
    // Under SQLite's parameter limit.
    private const int BatchSize = 500;

    /// <inheritdoc />
    public Task<IReadOnlyList<ItemPairChange>> GetQueuedAsync(int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        return connections.ReadAsync<IReadOnlyList<ItemPairChange>>(
            async (db, token) =>
            {
                var queued = await db.Database
                    .SqlQuery<string>($"""SELECT "item_id" AS "Value" FROM "item_pair_dirty" LIMIT {limit}""")
                    .ToListAsync(token)
                    .ConfigureAwait(false);
                return await EvaluateAsync(db, [.. queued.Select(Id<MediaItem>.Parse)], token).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlySet<Id<MediaItem>>> ApplyAsync(IReadOnlyCollection<ItemPairChange> changes, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);

        var written = new HashSet<Id<MediaItem>>();
        foreach (var batch in changes.Chunk(BatchSize))
        {
            written.UnionWith(await writer.ExecuteAsync((db, token) => ApplyAsync(db, batch, now, token), cancellationToken).ConfigureAwait(false));
        }

        if (written.Count > 0)
        {
            items.RaiseChanged();
        }

        return written;
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Id<MediaItem>, Id<MediaItem>>> GetMainItemsAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        return connections.ReadAsync<IReadOnlyDictionary<Id<MediaItem>, Id<MediaItem>>>(
            async (db, token) =>
            {
                var mains = new Dictionary<Id<MediaItem>, Id<MediaItem>>();
                foreach (var batch in itemIds.Distinct().Chunk(BatchSize).Select(chunk => chunk.ToList()))
                {
                    foreach (var pair in await db.ItemPairs.AsNoTracking().Where(pair => batch.Contains(pair.ItemId)).ToListAsync(token).ConfigureAwait(false))
                    {
                        mains[pair.ItemId] = pair.MainItemId;
                    }
                }

                return mains;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ItemPair>> GetPairsAsync(IReadOnlyCollection<Id<MediaItem>> mainItemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mainItemIds);

        return connections.ReadAsync<IReadOnlyList<ItemPair>>(
            async (db, token) =>
            {
                var pairs = new List<ItemPair>();
                foreach (var batch in mainItemIds.Distinct().Chunk(BatchSize).Select(chunk => chunk.ToList()))
                {
                    pairs.AddRange(await db.ItemPairs.AsNoTracking().Where(pair => batch.Contains(pair.MainItemId)).ToListAsync(token).ConfigureAwait(false));
                }

                return pairs;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> AnyCountedAsync(CancellationToken cancellationToken = default) => connections.ReadAsync(
        (db, token) => db.ItemPairs.AnyAsync(
            pair => db.MediaItems.Any(item => item.Id == pair.ItemId && item.Status != MediaItemStatus.Missing && item.Status != MediaItemStatus.Excluded),
            token),
        cancellationToken);

    private static async Task<IReadOnlyList<Id<MediaItem>>> ApplyAsync(LibraryDbContext db, ItemPairChange[] batch, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // The changes were read outside this write: one that no longer matches the files stays queued for the next read.
        var current = (await EvaluateAsync(db, [.. batch.Select(change => change.ItemId)], cancellationToken).ConfigureAwait(false)).ToHashSet();
        List<ItemPairChange> valid = [.. batch.Where(current.Contains)];
        List<ItemPairChange> changed = [.. valid.Where(change => change.IsChanged)];

        List<Id<MediaItem>> unpaired = [.. changed.Where(change => change.OldMainId is not null).Select(change => change.ItemId)];
        if (unpaired.Count > 0)
        {
            await db.ItemPairs.Where(pair => unpaired.Contains(pair.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        db.ItemPairs.AddRange(changed.Where(change => change.NewMainId is not null).Select(change => new ItemPair(change.ItemId, change.NewMainId!.Value, now)));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Last, because deleting a pair queues its item again.
        foreach (var change in valid)
        {
            await db.Database
                .ExecuteSqlAsync($"""DELETE FROM "item_pair_dirty" WHERE "item_id" = {change.ItemId.ToString()}""", cancellationToken)
                .ConfigureAwait(false);
        }

        return [.. changed.Select(change => change.ItemId)];
    }

    // What the pairs of the items are and should be, in the order asked. A deleted item has no pair to change.
    private static async Task<IReadOnlyList<ItemPairChange>> EvaluateAsync(LibraryDbContext db, List<Id<MediaItem>> itemIds, CancellationToken cancellationToken)
    {
        var changes = new List<ItemPairChange>(itemIds.Count);
        foreach (var itemId in itemIds)
        {
            var pair = await db.ItemPairs.AsNoTracking().SingleOrDefaultAsync(pair => pair.ItemId == itemId, cancellationToken).ConfigureAwait(false);
            var id = itemId.ToString();

            // The item itself and the files in its folder with the same path up to the last dot. The range is read from
            // ix_media_item_path_nocase; '/' is the character after '.'.
            var rows = await db.Database
                .SqlQuery<FileRow>(
                    $"""
                    WITH "raw" AS (
                        SELECT "folder_id", rtrim("path", replace("path", '.', '')) AS "stem" FROM "media_item" WHERE "id" = {id})
                    SELECT m."id" AS "Id", m."path" AS "Path", m."status" AS "Status", t."container_format" AS "Format",
                        CASE WHEN t."date_taken_source" = {(int)DateTakenSource.ExifDateTimeOriginal} THEN t."date_taken" END AS "CapturedAt"
                    FROM "raw" r
                    JOIN "media_item" m ON m."folder_id" = r."folder_id"
                        AND m."path" COLLATE NOCASE >= r."stem"
                        AND m."path" COLLATE NOCASE < substr(r."stem", 1, length(r."stem") - 1) || '/'
                    LEFT JOIN "technical_metadata" t ON t."item_id" = m."id"
                    """)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var files = rows.ConvertAll(row => row.ToFile());
            var raw = files.Find(file => file.Id == itemId);
            changes.Add(new ItemPairChange(
                itemId,
                pair?.MainItemId,
                raw is null ? null : RawPairing.FindMain(raw, files.Where(file => file.Id != itemId), pair?.MainItemId)));
        }

        return changes;
    }

    private sealed record FileRow(string Id, string Path, int Status, string? Format, long? CapturedAt)
    {
        public PairingFile ToFile() => new(
            Id<MediaItem>.Parse(Id),
            RelativePath.From(Path),
            Format,
            (MediaItemStatus)Status,
            CapturedAt is { } milliseconds ? DateTime.UnixEpoch.AddMilliseconds(milliseconds) : null);
    }
}
