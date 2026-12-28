using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.CustomFields;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.History;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Reads the edit history and undoes operations from it (E07-S07). <see cref="MetadataChangeLog"/> writes it.
/// </summary>
/// <param name="connections">Connection factory of the library.</param>
/// <param name="writer">Writer of the library.</param>
/// <param name="metadata">The metadata repository, whose listeners hear about an undo.</param>
/// <param name="timeProvider">Clock.</param>
internal sealed partial class MetadataHistoryRepository(
    LibraryConnectionFactory connections,
    LibraryWriter writer,
    ItemMetadataRepository metadata,
    TimeProvider timeProvider) : IMetadataHistoryRepository
{
    /// <inheritdoc />
    public Task<MetadataLogOperation?> GetOperationAsync(Id<MetadataOperation> operationId, CancellationToken cancellationToken = default) =>
        connections.ReadAsync((db, token) => FindAsync(db, operationId, token), cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<MetadataLogOperation>> GetOperationsAsync(
        IReadOnlyCollection<MetadataOperationKind> kinds,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        return connections.ReadAsync<IReadOnlyList<MetadataLogOperation>>(
            async (db, token) => await db.MetadataLogOperations.AsNoTracking()
                .Where(operation => kinds.Contains(operation.Kind))

                // An entry whose items were all removed has nothing to show, unlike one that never had any.
                .Where(operation => operation.ItemCount == 0 || db.MetadataLogChanges.Any(change => change.OperationRowId == operation.Id))
                .OrderByDescending(operation => operation.StartedAt).ThenByDescending(operation => operation.Id)
                .Skip(offset).Take(limit)
                .ToListAsync(token).ConfigureAwait(false),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<MetadataUndoCounts> PreviewUndoAsync(Id<MetadataOperation> operationId, CancellationToken cancellationToken = default)
    {
        var counts = MetadataUndoCounts.None;
        string? last = string.Empty;
        while (last is not null)
        {
            (counts, last) = await connections.ReadAsync(
                async (db, token) =>
                {
                    await using var snapshot = await db.BeginSnapshotAsync(token).ConfigureAwait(false);
                    if (await FindAsync(db, operationId, token).ConfigureAwait(false) is not { UndoneAt: null, Kind: not MetadataOperationKind.Undo } logged)
                    {
                        return (counts, null);
                    }

                    var undo = await FindUndoAsync(db, operationId, token).ConfigureAwait(false);
                    var batch = await ReadBatchAsync(db, logged, undo?.Id, last, token).ConfigureAwait(false);
                    var sum = batch.Items.Aggregate(counts, (total, item) => Add(total, item));
                    return (sum, batch.Last);
                },
                cancellationToken).ConfigureAwait(false);
        }

        return counts;
    }

    /// <inheritdoc />
    public async Task<MetadataUndoCounts> UndoAsync(
        Id<MetadataOperation> operationId,
        Action<IReadOnlyList<Id<MediaItem>>>? written = null,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var running = BeginUndo(operationId);
        var counts = MetadataUndoCounts.None;
        var handled = 0;
        string? last = string.Empty;
        MetadataOperation? undo = null;
        while (last is not null)
        {
            var (batch, restored) = await writer.ExecuteAsync(
                async (db, token) =>
                {
                    List<Id<MediaItem>> restored = [];
                    if (await FindAsync(db, operationId, token).ConfigureAwait(false) is not { UndoneAt: null, Kind: not MetadataOperationKind.Undo } logged)
                    {
                        return (new Batch([], 0, null), restored);
                    }

                    if (IsOfDefinition(logged.Kind))
                    {
                        throw new NotSupportedException("A custom field operation is undone with its definition, by the custom field repository.");
                    }

                    // An undo that was stopped goes on under its own entry, which tells what it has put back already.
                    var earlier = await FindUndoAsync(db, operationId, token).ConfigureAwait(false);
                    undo ??= new MetadataOperation(MetadataOperationKind.Undo)
                    {
                        Id = earlier?.OperationId ?? Id<MetadataOperation>.New(),
                        Undoes = operationId,
                        KeepsTagLayers = logged.KeepsTagLayers,
                        Detail = (logged.Detail ?? new MetadataOperationDetail()) with { UndoneKind = logged.Kind },
                    };
                    var now = timeProvider.GetUtcNow();
                    var batch = await ReadBatchAsync(db, logged, earlier?.Id, last, token).ConfigureAwait(false);
                    foreach (var item in batch.Items.Where(item => item.ToRestore.Count > 0))
                    {
                        var newerRuns = logged.KeepsTagLayers ? FindRunsToRestore(logged, item.Metadata, item.ToRestore) : null;
                        foreach (var change in item.ToRestore)
                        {
                            if (logged.KeepsTagLayers && change.Key.Tag is not null)
                            {
                                item.Metadata.RestoreTagLayers(change.Key, change.TagLayers, newerRuns);
                            }
                            else
                            {
                                item.Metadata.RestoreState(change.Key, change.Before, now);
                            }
                        }

                        await ItemMetadataRepository.ReplaceAsync(db, item.Metadata, item.Current, undo, now, token).ConfigureAwait(false);
                        restored.Add(item.Metadata.ItemId);
                    }

                    // With every value skipped nothing was undone.
                    if (batch.Last is null && (earlier is not null || restored.Count > 0))
                    {
                        await db.MetadataLogOperations.Where(operation => operation.Id == logged.Id)
                            .ExecuteUpdateAsync(setters => setters.SetProperty(operation => operation.UndoneAt, now), token).ConfigureAwait(false);
                    }

                    return (batch, restored);
                },
                cancellationToken).ConfigureAwait(false);
            last = batch.Last;
            counts = batch.Items.Aggregate(counts, (total, item) => Add(total, item));
            if (restored.Count > 0)
            {
                metadata.RaiseChanged();
                written?.Invoke(restored);
            }

            progress?.Report(handled += batch.ItemCount);
        }

        return counts;
    }

    private static MetadataUndoCounts Add(MetadataUndoCounts counts, UndoItem item) => new(
        counts.RestoredItems + (item.ToRestore.Count > 0 ? 1 : 0),
        counts.SkippedItems + (item.Skipped > 0 ? 1 : 0),
        counts.SkippedValues + item.Skipped);

    private static Task<MetadataLogOperation?> FindAsync(LibraryDbContext db, Id<MetadataOperation> operationId, CancellationToken cancellationToken) =>
        db.MetadataLogOperations.AsNoTracking().SingleOrDefaultAsync(operation => operation.OperationId == operationId, cancellationToken);

    private static Task<MetadataLogOperation?> FindUndoAsync(LibraryDbContext db, Id<MetadataOperation> operationId, CancellationToken cancellationToken) =>
        db.MetadataLogOperations.AsNoTracking().Where(operation => operation.Undoes == operationId).OrderByDescending(operation => operation.Id)
            .FirstOrDefaultAsync(cancellationToken);

    // The next items of an operation in the order of their IDs, without those an earlier undo has put back.
    private static async Task<Batch> ReadBatchAsync(
        LibraryDbContext db,
        MetadataLogOperation logged,
        long? undoRow,
        string after,
        CancellationToken cancellationToken)
    {
        var page = await db.Database.SqlQuery<string>(
            $"""
            SELECT DISTINCT "item_id" AS "Value" FROM "metadata_log_change"
            WHERE "operation_row_id" = {logged.Id} AND "item_id" > {after}
            ORDER BY "item_id" LIMIT {MediaItemRepository.BatchSize}
            """).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = page.ConvertAll(Id<MediaItem>.Parse);
        var changes = (await db.MetadataLogChanges.AsNoTracking().Where(change => change.OperationRowId == logged.Id && ids.Contains(change.ItemId))
            .OrderBy(change => change.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(change => change.ItemId);
        if (undoRow is { } row)
        {
            // Put back already, unless the operation went on and changed the item again.
            var done = await db.MetadataLogChanges.Where(change => change.OperationRowId == row && ids.Contains(change.ItemId))
                .GroupBy(change => change.ItemId).Select(group => new { ItemId = group.Key, Last = group.Max(change => change.Id) })
                .ToDictionaryAsync(item => item.ItemId, item => item.Last, cancellationToken).ConfigureAwait(false);
            ids.RemoveAll(id => done.TryGetValue(id, out var last) && last > changes[id].Last().Id);
        }

        var loaded = await ItemMetadataRepository.LoadManyAsync(db, ids, cancellationToken).ConfigureAwait(false);
        var rules = changes.SelectMany(item => item).Any(change => change.Key.CustomField is not null)
            ? await CustomFieldRules.LoadAsync(db, cancellationToken).ConfigureAwait(false)
            : null;
        return new Batch(
            [.. ids.Select(id => Plan(loaded[id], logged, changes[id], rules))],
            page.Count,
            page.Count < MediaItemRepository.BatchSize ? null : page[^1]);
    }

    // The newer runs that may take over a tag of the run they replaced: those that hold the tag the operation gave in its
    // place, also if the user rejected it, or any if it only took tags away. Otherwise the newer run never found the tag.
    private static HashSet<Id<AnalysisRun>>? FindRunsToRestore(MetadataLogOperation logged, ItemMetadata metadata, IEnumerable<MetadataLogChange> changes)
    {
        // A merge into a tag the item had already logs no change of that tag, so the operation itself names it.
        HashSet<TagName> given = logged.Kind switch
        {
            MetadataOperationKind.TagRename or MetadataOperationKind.TagMerge when logged.Detail?.NewName is { } name => [TagName.From(name)],
            MetadataOperationKind.TagDelete => [],
            _ => [.. changes.Where(change => change.OldValue is null).Select(change => change.Key.Tag).OfType<TagName>()],
        };
        return given.Count == 0
            ? null
            : [.. metadata.Tags.Where(tag => tag.RunId is not null && given.Contains(tag.Tag)).Select(tag => tag.RunId!.Value)];
    }

    // The old value of a custom field can't come back if the field was deleted or got another type since. The undo of such
    // an operation itself brings the field back first (ICustomFieldRepository.UndoAsync).
    private static bool CanRestore(MetadataLogChange change, MetadataLogOperation logged, CustomFieldRules? rules) =>
        change.Key.CustomField is not { } field || change.OldValue is null || IsOfDefinition(logged.Kind)
        || (CustomFieldValue.FromLogValue(change.OldValue) is { } value && rules!.CanHold(new Id<CustomField>(field), value));

    private static bool IsOfDefinition(MetadataOperationKind kind) =>
        kind is MetadataOperationKind.CustomFieldChange or MetadataOperationKind.CustomFieldDelete or MetadataOperationKind.CustomFieldChoiceDelete;

    // An operation can have changed the same value of an item twice: what counts is the first old and the last new state.
    private static UndoItem Plan(ItemMetadata item, MetadataLogOperation logged, IEnumerable<MetadataLogChange> changes, CustomFieldRules? rules)
    {
        var current = MetadataSnapshot.Of(item, logged.KeepsTagLayers);
        List<MetadataLogChange> toRestore = [];
        var skipped = 0;
        var total = 0;
        foreach (var group in changes.GroupBy(change => change.Key))
        {
            if (group.Key == MetadataKey.FirstValues)
            {
                // Values that weren't logged can't be put back, and the counts say so.
                total++;
                skipped++;
                continue;
            }

            if (group.Key.Field is null && group.Key.Tag is null && group.Key.CustomField is null)
            {
                throw new NotSupportedException($"'{group.Key}' can't be put back from the history.");
            }

            total++;
            if (current[group.Key].Fingerprint == group.Last().NewFingerprint && CanRestore(group.First(), logged, rules))
            {
                toRestore.Add(group.First());
            }
            else
            {
                skipped++;
            }
        }

        // The tags a tag operation gave and took belong together: half of them would leave the item with both or none.
        return logged.KeepsTagLayers && skipped > 0
            ? new UndoItem(item, current, [], total)
            : new UndoItem(item, current, toRestore, skipped);
    }

    /// <summary>
    /// A batch of an undo.
    /// </summary>
    /// <param name="Items">The items to look at.</param>
    /// <param name="ItemCount">The number of the operation's items passed, with those put back earlier.</param>
    /// <param name="Last">The last item ID, or <see langword="null"/> after the last batch.</param>
    private sealed record Batch(IReadOnlyList<UndoItem> Items, int ItemCount, string? Last);

    /// <summary>
    /// An item of an undo.
    /// </summary>
    /// <param name="Metadata">Its metadata.</param>
    /// <param name="Current">What it shows now.</param>
    /// <param name="ToRestore">The changes to put back.</param>
    /// <param name="Skipped">The number of changes to skip.</param>
    private sealed record UndoItem(ItemMetadata Metadata, MetadataSnapshot Current, IReadOnlyList<MetadataLogChange> ToRestore, int Skipped);
}
