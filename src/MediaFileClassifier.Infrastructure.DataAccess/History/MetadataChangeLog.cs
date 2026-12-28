using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.History;

/// <summary>
/// Writes the edit history (E07-S07): one entry per operation and below it one change per item and field or tag whose
/// visible value or source changed (D1165). It runs inside the write it describes, so neither is stored without the
/// other.
/// </summary>
internal static class MetadataChangeLog
{
    // The entry comes with its first change and grows with every batch, item by item. An operation that goes on after it
    // was undone can be undone again, for what it changed since.
    private const string UpsertOperation = """
        INSERT INTO "metadata_log_operation"
            ("operation_id", "kind", "started_at", "last_changed_at", "item_count", "job_id", "detail", "undoes", "keeps_tag_layers", "is_pruned")
        VALUES ($operation, $kind, $now, $now, 1, $job, $detail, $undoes, $keeps, 0)
        ON CONFLICT ("operation_id") DO UPDATE SET
            "last_changed_at" = max("last_changed_at", excluded."last_changed_at"),
            "undone_at" = NULL,
            "item_count" = "item_count" + NOT EXISTS (
                SELECT 1 FROM "metadata_log_change" c WHERE c."operation_row_id" = "metadata_log_operation"."id" AND c."item_id" = $item)
        RETURNING "id";
        """;

    /// <summary>
    /// Logs what a write changed on one item. The changes are added to the context; the caller saves them.
    /// </summary>
    /// <param name="db">The writer's context.</param>
    /// <param name="metadata">The item's metadata as it's written.</param>
    /// <param name="before">What the item showed before.</param>
    /// <param name="operation">The operation.</param>
    /// <param name="now">The time of the change.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the changes are added.</returns>
    public static async Task AddAsync(
        LibraryDbContext db,
        ItemMetadata metadata,
        MetadataSnapshot before,
        MetadataOperation operation,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var after = MetadataSnapshot.Of(metadata, operation.KeepsTagLayers);
        var changes = before.ChangesTo(after);

        // A first analysis, also one approved in Review, or an import into an item that showed nothing.
        var startsItem = operation.Kind switch
        {
            MetadataOperationKind.Analysis or MetadataOperationKind.Review => !before.HasRuns && after.HasRuns,
            MetadataOperationKind.Import => before.IsEmpty && changes.Count > 0,
            _ => false,
        };
        if (startsItem || (changes.Count > 0 && await BelongsToFirstValuesAsync(db, metadata.ItemId, operation, cancellationToken).ConfigureAwait(false)))
        {
            // One line without values. Only what has a history already gets its own change, so that the value after a
            // logged change can always be found: it's the old value of the next one.
            var known = (await db.MetadataLogChanges.Where(change => change.ItemId == metadata.ItemId).Select(change => change.Key).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
            changes = [.. changes.Where(change => known.Contains(change.Key))];
            if (startsItem)
            {
                changes = [new MetadataChange(MetadataKey.FirstValues, MetadataState.None, MetadataState.None, null), .. changes];
            }
        }

        if (changes.Count == 0)
        {
            return;
        }

        var row = await AddOperationAsync(db, metadata.ItemId, operation, now, cancellationToken).ConfigureAwait(false);
        db.MetadataLogChanges.AddRange(changes.Select(change => new MetadataLogChange
        {
            OperationRowId = row,
            ItemId = metadata.ItemId,
            Key = change.Key,
            ChangedAt = now,
            OldSource = change.Before.Source,
            OldValue = change.Before.Value,
            NewFingerprint = change.After.Fingerprint,
            TagLayers = change.TagLayers,
        }));
    }

    /// <summary>
    /// Logs an operation that changed no item, so that it can be undone.
    /// </summary>
    /// <param name="db">The writer's context.</param>
    /// <param name="operation">The operation.</param>
    /// <param name="now">The time of the change.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the operation is saved.</returns>
    public static async Task AddWithoutItemsAsync(LibraryDbContext db, MetadataOperation operation, DateTimeOffset now, CancellationToken cancellationToken)
    {
        db.MetadataLogOperations.Add(new MetadataLogOperation
        {
            OperationId = operation.Id,
            Kind = operation.Kind,
            StartedAt = now,
            LastChangedAt = now,
            Detail = operation.Detail,
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        db.ChangeTracker.Clear();
    }

    /// <summary>
    /// Deletes the history of the given items that were removed from the library. A removed item keeps its row, so the
    /// foreign key doesn't do it.
    /// </summary>
    /// <param name="db">The writer's context.</param>
    /// <param name="itemIds">The items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the history is deleted.</returns>
    public static Task DeleteForRemovedItemsAsync(LibraryDbContext db, IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken) =>
        db.MetadataLogChanges
            .Where(change => itemIds.Contains(change.ItemId)
                && db.MediaItems.Any(item => item.Id == change.ItemId && item.Status == MediaItemStatus.Excluded))
            .ExecuteDeleteAsync(cancellationToken);

    // The analyzers of one job each store their own run; together they are the item's first analysis. An import can merge
    // several package items into one item.
    private static async Task<bool> BelongsToFirstValuesAsync(
        LibraryDbContext db,
        Id<MediaItem> itemId,
        MetadataOperation operation,
        CancellationToken cancellationToken) =>
        operation.Kind is MetadataOperationKind.Analysis or MetadataOperationKind.Import
        && await db.MetadataLogChanges.AnyAsync(
            change => change.ItemId == itemId && change.Key == MetadataKey.FirstValues
                && db.MetadataLogOperations.Any(logged => logged.Id == change.OperationRowId
                    && (logged.OperationId == operation.Id
                        || (logged.Kind == MetadataOperationKind.Analysis && operation.JobId != null && logged.JobId == operation.JobId))),
            cancellationToken).ConfigureAwait(false);

    private static async Task<long> AddOperationAsync(
        LibraryDbContext db,
        Id<MediaItem> itemId,
        MetadataOperation operation,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var command = ((SqliteConnection)db.Database.GetDbConnection()).CreateCommand();
        command.CommandText = UpsertOperation;
        command.Parameters.AddWithValue("$operation", operation.Id.ToString());
        command.Parameters.AddWithValue("$kind", (int)operation.Kind);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$job", (object?)operation.JobId?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$detail", (object?)OperationDetailConverter.ToJson(operation.Detail) ?? DBNull.Value);
        command.Parameters.AddWithValue("$undoes", (object?)operation.Undoes?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$keeps", operation.KeepsTagLayers);
        command.Parameters.AddWithValue("$item", itemId.ToString());
        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }
}
