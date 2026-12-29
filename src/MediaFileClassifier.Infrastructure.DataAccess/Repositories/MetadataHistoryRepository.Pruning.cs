using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Deletes old history (MFC-533).
/// </summary>
internal sealed partial class MetadataHistoryRepository
{
    /// <summary>
    /// The most rows a transaction deletes, so other writes wait only shortly.
    /// </summary>
    internal const int PruneBatchSize = 2000;

    // What a row takes besides its texts: the item's ID in the table and both indexes, numbers, and room in the pages.
    // SQLite's own count (dbstat) isn't in the build the app uses. Checked in MetadataHistoryPerformanceTests.
    private const int RowOverhead = 170;

    // The operations being undone right now, whose rows the undo still reads.
    private readonly List<Id<MetadataOperation>> undoing = [];

    /// <inheritdoc />
    public Task<int> CountPrunableAsync(DateTimeOffset? cutoff, CancellationToken cancellationToken = default) =>
        connections.ReadAsync(
            async (db, token) =>
            {
                await using var snapshot = await db.BeginSnapshotAsync(token).ConfigureAwait(false);
                var (old, _) = await FindOldAsync(db, cutoff, token).ConfigureAwait(false);
                return await db.MetadataLogChanges.CountAsync(change => old.Any(operation => operation.Id == change.OperationRowId), token).ConfigureAwait(false);
            },
            cancellationToken);

    /// <inheritdoc />
    public async Task<int> PruneAsync(DateTimeOffset? cutoff, CancellationToken cancellationToken = default)
    {
        await writer.ExecuteAsync((db, token) => MarkAsync(db, cutoff, token), cancellationToken).ConfigureAwait(false);
        return await DeleteMarkedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> ClearAsync(Library library, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);

        var modified = now > library.ModifiedAt ? now : library.ModifiedAt;

        // The date goes with the mark: a clearing that is stopped before it changes neither, and one stopped later has both.
        await writer.ExecuteAsync(
            async (db, token) =>
            {
                await db.Libraries.Where(row => row.Id == library.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.HistoryStartedAt, now).SetProperty(row => row.ModifiedAt, modified), token).ConfigureAwait(false);
                return await MarkAsync(db, null, token).ConfigureAwait(false);
            },
            _ => library.RestartHistory(now),
            cancellationToken).ConfigureAwait(false);
        return await DeleteMarkedAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> DeleteMarkedAsync(CancellationToken cancellationToken)
    {
        var total = 0;
        while (true)
        {
            var (changes, operations) = await writer.ExecuteAsync(DeleteBatchAsync, cancellationToken).ConfigureAwait(false);
            total += changes;
            if (changes == 0 && operations == 0)
            {
                return total;
            }
        }
    }

    /// <inheritdoc />
    public Task<long> GetSizeAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync(
            (db, token) => db.Database.SqlQuery<long>(
                $"""
                SELECT
                    (SELECT count(*) * {RowOverhead} + coalesce(sum(octet_length("key") + coalesce(octet_length("old_value"), 0) + coalesce(octet_length("tag_layers"), 0)), 0)
                     FROM "metadata_log_change")
                    + (SELECT count(*) * {RowOverhead} + coalesce(sum(coalesce(octet_length("detail"), 0)), 0) FROM "metadata_log_operation") AS "Value"
                """).SingleAsync(token),
            cancellationToken);

    // The operations to prune, and the time all of them ended before.
    private async Task<(IQueryable<MetadataLogOperation> Old, DateTimeOffset End)> FindOldAsync(
        LibraryDbContext db,
        DateTimeOffset? cutoff,
        CancellationToken cancellationToken)
    {
        var running = await ActiveTagOperations(db).Select(operation => operation.OperationId).ToListAsync(cancellationToken).ConfigureAwait(false);
        lock (undoing)
        {
            running.AddRange(undoing);
        }

        if (cutoff is not { } end)
        {
            // The entry of an undo that runs stays with what it undoes, so it can be stopped and go on.
            return (
                db.MetadataLogOperations.Where(operation => !running.Contains(operation.OperationId)
                    && (operation.Undoes == null || !running.Contains(operation.Undoes.Value))),
                DateTimeOffset.MaxValue);
        }

        // Nothing that ended after a kept operation started goes: the new value of a change is the old value of the next
        // one, so a gap would lose it. What stays for that can have started earlier still, so look again until nothing does.
        while (true)
        {
            var current = end;
            var firstKept = await db.MetadataLogOperations.Where(operation => operation.LastChangedAt >= current || running.Contains(operation.OperationId))
                .MinAsync(operation => (DateTimeOffset?)operation.StartedAt, cancellationToken).ConfigureAwait(false);
            if (firstKept is not { } start || start >= current)
            {
                return (db.MetadataLogOperations.Where(operation => operation.LastChangedAt < current), current);
            }

            end = start;
        }
    }

    private static IQueryable<TagOperation> ActiveTagOperations(LibraryDbContext db) => db.TagOperations.Where(operation =>
        operation.Waiting != null || operation.State == TagOperationState.New || operation.State == TagOperationState.Running || operation.State == TagOperationState.Undoing);

    // From here on nothing finds the operations, so none is ever seen or undone by half. The new ID lets an operation that
    // goes on, such as an analysis paused for long, start an entry of its own.
    private async Task<int> MarkAsync(LibraryDbContext db, DateTimeOffset? cutoff, CancellationToken cancellationToken)
    {
        var (old, end) = await FindOldAsync(db, cutoff, cancellationToken).ConfigureAwait(false);
        var logged = db.MetadataLogOperations;
        var values = db.CustomValueRows.AsQueryable();

        // What changed no item has no entry in the log, and goes by its own time. Tag rules stay.
        var active = ActiveTagOperations(db);
        await db.TagOperations.Where(row => !active.Any(operation => operation.Id == row.Id)
                && (old.Any(operation => operation.OperationId == row.OperationId)
                    || (row.ChangedAt < end && !logged.Any(operation => operation.OperationId == row.OperationId))))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.CustomFieldChoices.Where(row => row.DeletedBy != null && !values.Any(value => value.ChoiceId == row.Id)
                && (old.Any(operation => operation.OperationId == row.DeletedBy)
                    || (row.DeletedAt < end && !logged.Any(operation => operation.OperationId == row.DeletedBy))))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.CustomFields.Where(row => row.DeletedBy != null && !values.Any(value => value.FieldId == row.Id)
                && (old.Any(operation => operation.OperationId == row.DeletedBy)
                    || (row.DeletedAt < end && !logged.Any(operation => operation.OperationId == row.DeletedBy))))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        var marked = await old.ExecuteUpdateAsync(setters => setters.SetProperty(operation => operation.IsPruned, true), cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE "metadata_log_operation" SET "operation_id" = lower(hex(randomblob(16))), "undoes" = NULL
            WHERE "is_pruned" AND length("operation_id") = 36
            """,
            cancellationToken).ConfigureAwait(false);
        return marked;
    }

    private static async Task<(int Changes, int Operations)> DeleteBatchAsync(LibraryDbContext db, CancellationToken cancellationToken)
    {
        var rows = await db.MetadataLogOperations.IgnoreQueryFilters().Where(operation => operation.IsPruned).OrderBy(operation => operation.Id)
            .Select(operation => operation.Id).Take(PruneBatchSize).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return (0, 0);
        }

        var changes = await db.MetadataLogChanges
            .Where(change => db.MetadataLogChanges.Where(old => rows.Contains(old.OperationRowId)).Select(old => old.Id).Take(PruneBatchSize).Contains(change.Id))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var operations = changes == PruneBatchSize
            ? 0
            : await db.MetadataLogOperations.IgnoreQueryFilters().Where(operation => rows.Contains(operation.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return (changes, operations);
    }

    private RunningUndo BeginUndo(Id<MetadataOperation> operationId)
    {
        lock (undoing)
        {
            undoing.Add(operationId);
        }

        return new RunningUndo(this, operationId);
    }

    /// <summary>
    /// Keeps an operation from being pruned while it's undone.
    /// </summary>
    private sealed class RunningUndo(MetadataHistoryRepository history, Id<MetadataOperation> operationId) : IDisposable
    {
        public void Dispose()
        {
            lock (history.undoing)
            {
                history.undoing.Remove(operationId);
            }
        }
    }
}
