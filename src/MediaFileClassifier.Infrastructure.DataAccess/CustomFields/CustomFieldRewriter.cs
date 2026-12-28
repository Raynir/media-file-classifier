using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.History;
using MediaFileClassifier.Infrastructure.DataAccess.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Search;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.CustomFields;

/// <summary>
/// Rewrites the values of one field on many items inside the caller's transaction, with their log entries and search
/// text. It touches nothing else of the items, which makes it much faster than a write of their whole metadata.
/// </summary>
internal static class CustomFieldRewriter
{
    /// <summary>
    /// Gives items new values.
    /// </summary>
    /// <param name="db">The library.</param>
    /// <param name="fieldId">The field.</param>
    /// <param name="values">The new value of each item, <see langword="null"/> for none. A choice has its name.</param>
    /// <param name="operation">The logged operation.</param>
    /// <param name="now">The time.</param>
    /// <param name="progress">Reports the items done.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when all are written.</returns>
    public static async Task WriteAsync(
        LibraryDbContext db,
        Id<CustomField> fieldId,
        IReadOnlyDictionary<Id<MediaItem>, CustomFieldValue?> values,
        MetadataOperation operation,
        DateTimeOffset now,
        IProgress<CustomFieldProgress>? progress,
        CancellationToken cancellationToken)
    {
        var done = 0;
        foreach (var batch in values.Keys.Chunk(MediaItemRepository.BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var custom = await CustomValueStore.LoadAsync(db, batch, cancellationToken).ConfigureAwait(false);

            // Only texts and choices are in the search text, and only that needs the rest of the metadata.
            var searched = batch.Where(id => IsSearched(values[id]) || custom[id].Any(entry => entry.FieldId == fieldId && IsSearched(entry.Value))).ToList();
            var full = searched.Count > 0
                ? await ItemMetadataRepository.LoadManyAsync(db, searched, cancellationToken).ConfigureAwait(false)
                : new Dictionary<Id<MediaItem>, ItemMetadata>();

            await db.CustomValueRows.Where(value => value.FieldId == fieldId && batch.Contains(value.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            foreach (var itemId in batch)
            {
                var metadata = full.GetValueOrDefault(itemId) ?? new ItemMetadata(itemId, customValues: custom[itemId]);
                var before = MetadataSnapshot.Of(metadata);
                metadata.SetCustomValue(fieldId, values[itemId], now);
                if (metadata.CustomValues.FirstOrDefault(entry => entry.FieldId == fieldId) is { } entry)
                {
                    db.CustomValueRows.Add(CustomValue.From(itemId, entry));
                }

                await MetadataChangeLog.AddAsync(db, metadata, before, operation, now, cancellationToken).ConfigureAwait(false);
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();
            foreach (var metadata in full.Values)
            {
                await SearchStore.UpdateTextAsync(db, metadata, cancellationToken).ConfigureAwait(false);
            }

            done += batch.Length;
            progress?.Report(new CustomFieldProgress(done, values.Count));
        }
    }

    /// <summary>
    /// Writes the search text of items again, after a choice of theirs was renamed.
    /// </summary>
    /// <param name="db">The library, with the new name.</param>
    /// <param name="itemIds">The items.</param>
    /// <param name="progress">Reports the items done.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when all are written.</returns>
    public static async Task RefreshSearchTextAsync(
        LibraryDbContext db,
        IReadOnlyCollection<Id<MediaItem>> itemIds,
        IProgress<CustomFieldProgress>? progress,
        CancellationToken cancellationToken)
    {
        var done = 0;
        foreach (var batch in itemIds.Chunk(MediaItemRepository.BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var metadata in (await ItemMetadataRepository.LoadManyAsync(db, batch, cancellationToken).ConfigureAwait(false)).Values)
            {
                await SearchStore.UpdateTextAsync(db, metadata, cancellationToken).ConfigureAwait(false);
            }

            done += batch.Length;
            progress?.Report(new CustomFieldProgress(done, itemIds.Count));
        }
    }

    private static bool IsSearched(CustomFieldValue? value) => value?.Type is CustomFieldType.Text or CustomFieldType.Choice;
}
