using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Restores earlier values of one item (MFC-530).
/// </summary>
internal sealed partial class MetadataHistoryRepository
{
    /// <inheritdoc />
    public Task<HistoryRestorePreview?> PreviewRestoreAsync(
        Id<MediaItem> itemId,
        Id<MetadataOperation> operationId,
        HistoryRestoreTarget target,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        return connections.ReadAsync(
            async (db, token) =>
            {
                await using var snapshot = await db.BeginSnapshotAsync(token).ConfigureAwait(false);
                if (await ApplyRestoreAsync(db, itemId, operationId, target, token).ConfigureAwait(false) is not { } restore)
                {
                    return null;
                }

                var changes = restore.Before.ChangesTo(MetadataSnapshot.Of(restore.Metadata, restore.KeepsTagLayers));
                var custom = await CustomNames.LoadAsync(db, changes.Select(change => change.Key), token).ConfigureAwait(false);
                return new HistoryRestorePreview(
                    restore.ChangedAt,
                    [.. changes.Where(change => change.Before != change.After).Select(change => new HistoryRestoreValue(
                        change.Key, change.Before, change.After, restore.ChangedSince.Contains(change.Key), custom.Describe(change.Key, change.Before, change.After)))],
                    restore.Unavailable);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<HistoryRestoreResult?> RestoreAsync(
        Id<MediaItem> itemId,
        Id<MetadataOperation> operationId,
        HistoryRestoreTarget target,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        var result = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await ApplyRestoreAsync(db, itemId, operationId, target, token).ConfigureAwait(false) is not { } restore)
                {
                    return null;
                }

                var operation = new MetadataOperation(MetadataOperationKind.Restore) { KeepsTagLayers = restore.KeepsTagLayers };

                // A RAW file can have been paired since the view was loaded. Checked here, so no import comes in between.
                var pair = await db.ItemPairs.AsNoTracking().FirstOrDefaultAsync(row => row.ItemId == itemId, token).ConfigureAwait(false);
                if (pair is not null)
                {
                    return new HistoryRestoreResult(operation.Id, [], 0) { HiddenBehind = pair.MainItemId };
                }

                List<MetadataKey> keys = [.. restore.Before.ChangesTo(MetadataSnapshot.Of(restore.Metadata, restore.KeepsTagLayers)).Select(change => change.Key)];
                if (keys.Count > 0)
                {
                    await ItemMetadataRepository.ReplaceAsync(db, restore.Metadata, restore.Before, operation, timeProvider.GetUtcNow(), token).ConfigureAwait(false);
                }

                return new HistoryRestoreResult(operation.Id, keys, restore.Unavailable);
            },
            cancellationToken).ConfigureAwait(false);
        if (result is { Keys.Count: > 0 })
        {
            metadata.RaiseChanged();
        }

        return result;
    }

    // Changes the loaded metadata only. The preview shows the difference, and the restore writes it.
    private async Task<ItemRestore?> ApplyRestoreAsync(
        LibraryDbContext db,
        Id<MediaItem> itemId,
        Id<MetadataOperation> operationId,
        HistoryRestoreTarget target,
        CancellationToken cancellationToken)
    {
        if (await FindAsync(db, operationId, cancellationToken).ConfigureAwait(false) is not { } logged)
        {
            return null;
        }

        var changes = await db.MetadataLogChanges.AsNoTracking().Where(change => change.OperationRowId == logged.Id && change.ItemId == itemId)
            .OrderBy(change => change.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (changes.Count == 0)
        {
            return null;
        }

        var item = (await ItemMetadataRepository.LoadManyAsync(db, [itemId], cancellationToken).ConfigureAwait(false))[itemId];
        var groups = changes.Where(change => change.Key != MetadataKey.FirstValues && target.Includes(change.Key)).GroupBy(change => change.Key).ToList();
        var custom = await CustomNames.LoadAsync(db, groups.Select(group => group.Key), cancellationToken).ConfigureAwait(false);
        var layered = logged.KeepsTagLayers && groups.Exists(group => group.Key.Tag is not null);
        var before = MetadataSnapshot.Of(item, layered);
        var states = groups.ToDictionary(group => group.Key, group => FindRestoreState(group.Key, group.First().Before, before[group.Key], custom));
        var toRestore = groups.Where(group => states[group.Key] == HistoryRestoreState.Available).Select(group => group.First()).ToList();
        var now = timeProvider.GetUtcNow();
        if (layered && toRestore.Exists(change => change.Key.Tag is not null))
        {
            // The rows of all layers come back, so a tag of the AI is the AI's again. They belong together: a renamed tag
            // is one row taken and one given.
            var tags = groups.Where(group => group.Key.Tag is not null).Select(group => group.First()).ToList();
            var newerRuns = FindRunsToRestore(new UndoItem(item, before, tags, 0));
            if (newerRuns is null && tags.Exists(change => change.Before.Value is null || change.Before.Source == MetadataChangeSource.Rejected))
            {
                // The operation gave a tag that is gone by now, so no newer run holds it, and none found the old one.
                newerRuns = [];
            }

            foreach (var change in tags)
            {
                item.RestoreTagLayers(change.Key, change.TagLayers, newerRuns);
            }

            // The run of a row can be gone, but the user asked for this tag.
            var restored = MetadataSnapshot.Of(item);
            toRestore = [.. tags.Where(change => !IsSameValue(restored[change.Key], change.Before)), .. toRestore.Where(change => change.Key.Tag is null)];
        }

        foreach (var change in toRestore)
        {
            item.RestoreState(change.Key, change.Before, now);
        }

        return new ItemRestore(
            item,
            before,
            layered,
            changes[^1].ChangedAt,
            groups.Where(group => before[group.Key].Fingerprint != group.Last().NewFingerprint).Select(group => group.Key).ToHashSet(),
            states.Values.Count(state => state is not (HistoryRestoreState.Available or HistoryRestoreState.Current)));
    }

    /// <summary>
    /// A restore applied to the loaded metadata.
    /// </summary>
    /// <param name="Metadata">The metadata with the earlier values.</param>
    /// <param name="Before">What the item shows without the restore.</param>
    /// <param name="KeepsTagLayers">Whether tags of all layers change, so the log has to keep them.</param>
    /// <param name="ChangedAt">When the change was made.</param>
    /// <param name="ChangedSince">The values that were changed again since.</param>
    /// <param name="Unavailable">The number of values that can't be restored.</param>
    private sealed record ItemRestore(
        ItemMetadata Metadata,
        MetadataSnapshot Before,
        bool KeepsTagLayers,
        DateTimeOffset ChangedAt,
        IReadOnlySet<MetadataKey> ChangedSince,
        int Unavailable);
}
