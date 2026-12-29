using System.Linq.Expressions;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Reads the edit history for the sidecars (E07-S10-T03).
/// </summary>
/// <param name="connections">Opens connections to the library.</param>
internal sealed class SidecarChangeReader(LibraryConnectionFactory connections) : ISidecarChangeReader
{
    /// <inheritdoc />
    public Task<long> GetLatestPositionAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync(GetLatestAsync, cancellationToken);

    /// <inheritdoc />
    public Task<SidecarChanges> ReadChangesAsync(Id<IndexedFolder> folderId, long after, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        return connections.ReadAsync(
            async (db, token) =>
            {
                await using var snapshot = await db.BeginSnapshotAsync(token).ConfigureAwait(false);
                var latest = await GetLatestAsync(db, token).ConfigureAwait(false);
                var rows = await db.MetadataLogChanges.AsNoTracking()
                    .Where(change => change.Id > after && db.MediaItems.Any(item => item.Id == change.ItemId && item.FolderId == folderId))
                    .OrderBy(change => change.Id)
                    .Take(limit)
                    .Select(change => new { change.Id, change.ItemId, change.Key })
                    .ToListAsync(token).ConfigureAwait(false);
                var isLast = rows.Count < limit;
                var position = isLast ? Math.Max(latest, after) : rows[^1].Id;

                // IDs are never reused and a write that is rolled back takes none, so a missing one was deleted.
                var present = await db.MetadataLogChanges.LongCountAsync(change => change.Id > after && change.Id <= position, token).ConfigureAwait(false);
                return new SidecarChanges(
                    rows.GroupBy(row => row.ItemId).ToDictionary(group => group.Key, IReadOnlySet<MetadataKey> (group) => group.Select(row => row.Key).ToHashSet()),
                    position,
                    isLast,
                    present < position - after);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>> ReadKeysAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, long after, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        return ReadKeysAsync(change => itemIds.Contains(change.ItemId) && change.Id > after, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>> ReadUserKeysAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        return ReadKeysAsync(
            change => itemIds.Contains(change.ItemId) && (change.OldSource == MetadataChangeSource.Edited || change.OldSource == MetadataChangeSource.Accepted),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Id<MediaItem>>> ListSameNameItemsAsync(Id<MediaItem> itemId, CancellationToken cancellationToken = default)
    {
        var id = itemId.ToString();
        return connections.ReadAsync<IReadOnlyList<Id<MediaItem>>>(
            async (db, token) =>
            {
                // As ItemPairRepository finds a RAW file's pictures: the stem ends with the last dot, the range is read
                // from ix_media_item_path_nocase, and '/' is the character after '.'. Longer names (photo.edit.jpg) are
                // other files.
                var ids = await db.Database.SqlQuery<string>(
                    $"""
                    WITH "own" AS (
                        SELECT "folder_id", rtrim("path", replace("path", '.', '')) AS "stem" FROM "media_item" WHERE "id" = {id})
                    SELECT m."id" AS "Value"
                    FROM "own" o
                    JOIN "media_item" m ON m."folder_id" = o."folder_id"
                        AND m."path" COLLATE NOCASE >= o."stem"
                        AND m."path" COLLATE NOCASE < substr(o."stem", 1, length(o."stem") - 1) || '/'
                    WHERE m."id" <> {id}
                        AND instr(substr(m."path", length(o."stem") + 1), '.') = 0
                        AND instr(substr(m."path", length(o."stem") + 1), '/') = 0
                    """).ToListAsync(token).ConfigureAwait(false);
                return ids.ConvertAll(Id<MediaItem>.Parse);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<long> GetResumePositionAsync(long after, long through, CancellationToken cancellationToken = default) =>
        connections.ReadAsync(
            async (db, token) =>
            {
                ProcessingJobState[] finished = [ProcessingJobState.Completed, ProcessingJobState.Failed, ProcessingJobState.Cancelled];
                var open = await db.MetadataLogChanges
                    .Where(change => change.Id > after && change.Id <= through && change.Key == MetadataKey.FirstValues
                        && db.MetadataLogOperations.Any(operation => operation.Id == change.OperationRowId
                            && db.ProcessingJobs.Any(job => job.Id == operation.JobId && !finished.Contains(job.State))))
                    .MinAsync(change => (long?)change.Id, token).ConfigureAwait(false);
                return open - 1 ?? through;
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<Id<MediaItem>>> ListItemsAsync(Id<IndexedFolder> folderId, Id<MediaItem>? after, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var last = after?.ToString() ?? string.Empty;
        return connections.ReadAsync<IReadOnlyList<Id<MediaItem>>>(
            async (db, token) =>
            {
                var ids = await db.Database.SqlQuery<string>(
                    $"""
                    SELECT "id" AS "Value" FROM "media_item"
                    WHERE "folder_id" = {folderId.ToString()} AND "id" > {last} AND "status" <> {(int)MediaItemStatus.Excluded}
                    ORDER BY "id" LIMIT {limit}
                    """).ToListAsync(token).ConfigureAwait(false);
                return ids.ConvertAll(Id<MediaItem>.Parse);
            },
            cancellationToken);
    }

    private static async Task<long> GetLatestAsync(LibraryDbContext db, CancellationToken cancellationToken) =>
        (await db.Database.SqlQuery<long>(
            $"""SELECT "seq" AS "Value" FROM "sqlite_sequence" WHERE "name" = 'metadata_log_change'""").ToListAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault();

    private Task<IReadOnlyDictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>> ReadKeysAsync(Expression<Func<MetadataLogChange, bool>> filter, CancellationToken cancellationToken) =>
        connections.ReadAsync<IReadOnlyDictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>>(
            async (db, token) =>
            {
                var rows = await db.MetadataLogChanges.AsNoTracking()
                    .Where(filter)
                    .Select(change => new { change.ItemId, change.Key })
                    .Distinct()
                    .ToListAsync(token).ConfigureAwait(false);
                return rows.GroupBy(row => row.ItemId).ToDictionary(group => group.Key, IReadOnlySet<MetadataKey> (group) => group.Select(row => row.Key).ToHashSet());
            },
            cancellationToken);
}
