using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.CustomFields;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <content>
/// Takes back what changed a definition together with its values. The definition is restored first, then the values from
/// the edit history, all in one transaction.
/// </content>
internal sealed partial class CustomFieldRepository
{
    /// <inheritdoc />
    public async Task<CustomFieldChangeResult> UndoAsync(
        Id<MetadataOperation> operationId,
        CultureInfo culture,
        IProgress<CustomFieldProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(culture);

        var result = await writer.ExecuteAsync(
            async (db, token) =>
            {
                // Without an entry in the log no item had a value; the deleted row still knows its operation.
                var logged = await db.MetadataLogOperations.AsNoTracking().SingleOrDefaultAsync(row => row.OperationId == operationId, token).ConfigureAwait(false);
                if (logged is { UndoneAt: not null })
                {
                    return NotFound;
                }

                var undone = logged?.Kind == MetadataOperationKind.CustomFieldChange
                    ? await UndoTypeChangeAsync(db, logged, culture, progress, token).ConfigureAwait(false)
                    : await UndoDeletionAsync(db, operationId, logged, progress, token).ConfigureAwait(false);
                if (undone.Status == CustomFieldChangeStatus.Done && logged is not null)
                {
                    var now = timeProvider.GetUtcNow();
                    await db.MetadataLogOperations.Where(row => row.Id == logged.Id)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.UndoneAt, now), token).ConfigureAwait(false);
                }

                return undone;
            },
            cancellationToken).ConfigureAwait(false);
        return Raise(result);
    }

    private static MetadataOperation UndoOf(MetadataLogOperation logged) => new(MetadataOperationKind.Undo)
    {
        Undoes = logged.OperationId,
        Detail = (logged.Detail ?? new MetadataOperationDetail()) with { UndoneKind = logged.Kind },
    };

    // What the operation changed of each item that is still in the library.
    private static async Task<List<MetadataLogChange>> ReadChangesAsync(LibraryDbContext db, long operationRow, Id<CustomField> fieldId, CancellationToken cancellationToken)
    {
        var key = MetadataKey.OfCustomField(fieldId.Value);
        return await db.MetadataLogChanges.AsNoTracking().Where(change => change.OperationRowId == operationRow && change.Key == key)
            .OrderBy(change => change.ItemId).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    // A name taken meanwhile stays with the one that has it.
    private static string FreeName(string name, int length, ISet<string> taken)
    {
        for (var number = 1; taken.Contains(CustomField.KeyOf(name)); number++)
        {
            var suffix = number == 1 ? " (restored)" : string.Create(CultureInfo.InvariantCulture, $" (restored {number})");
            var stem = number == 1 ? name : name[..name.LastIndexOf(" (restored", StringComparison.Ordinal)];
            name = stem[..Math.Min(stem.Length, length - suffix.Length)].TrimEnd() + suffix;
        }

        return name;
    }

    private static async Task RestoreChoicesAsync(LibraryDbContext db, IReadOnlyList<CustomFieldChoice> deleted, HashSet<string> taken, CancellationToken cancellationToken)
    {
        foreach (var choice in deleted.OrderBy(choice => choice.Position))
        {
            // The others can have moved up since; the restored one goes before the one in its place.
            if (await db.CustomFieldChoices.AnyAsync(row => row.FieldId == choice.FieldId && row.DeletedAt == null && row.Position == choice.Position, cancellationToken).ConfigureAwait(false))
            {
                await db.CustomFieldChoices.Where(row => row.FieldId == choice.FieldId && row.DeletedAt == null && row.Position >= choice.Position)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Position, row => row.Position + 1), cancellationToken).ConfigureAwait(false);
            }

            var name = FreeName(choice.Name, CustomFieldLimits.ChoiceLength, taken);
            var key = CustomField.KeyOf(name);
            taken.Add(key);
            await db.CustomFieldChoices.Where(row => row.Id == choice.Id)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(row => row.Name, name).SetProperty(row => row.NameKey, key)
                        .SetProperty(row => row.DeletedAt, (DateTimeOffset?)null).SetProperty(row => row.DeletedBy, (Id<MetadataOperation>?)null),
                    cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<CustomFieldChangeResult> UndoDeletionAsync(
        LibraryDbContext db,
        Id<MetadataOperation> operationId,
        MetadataLogOperation? logged,
        IProgress<CustomFieldProgress>? progress,
        CancellationToken cancellationToken)
    {
        var field = await db.CustomFields.AsNoTracking().SingleOrDefaultAsync(row => row.DeletedBy == operationId, cancellationToken).ConfigureAwait(false);
        if (field is not null)
        {
            var taken = (await db.CustomFields.Where(row => row.DeletedAt == null).Select(row => row.NameKey).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
            // The free name first: the names of fields that aren't deleted are unique.
            await SaveFieldAsync(db, field.Id, FreeName(field.Name, CustomFieldLimits.NameLength, taken), field.Type, field.Unit, cancellationToken).ConfigureAwait(false);
            if (await db.CustomFields.AnyAsync(row => row.DeletedAt == null && row.Position == field.Position, cancellationToken).ConfigureAwait(false))
            {
                await db.CustomFields.Where(row => row.DeletedAt == null && row.Position >= field.Position)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Position, row => row.Position + 1), cancellationToken).ConfigureAwait(false);
            }

            await db.CustomFields.Where(row => row.Id == field.Id)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(row => row.DeletedAt, (DateTimeOffset?)null).SetProperty(row => row.DeletedBy, (Id<MetadataOperation>?)null),
                    cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var deleted = await db.CustomFieldChoices.AsNoTracking().Where(row => row.DeletedBy == operationId).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (deleted.Count == 0)
            {
                return NotFound;
            }

            field = await FindAsync(db, deleted[0].FieldId, cancellationToken).ConfigureAwait(false);
            if (field is not { Type: CustomFieldType.Choice })
            {
                return new CustomFieldChangeResult(CustomFieldChangeStatus.ChangedSince, [], deleted[0].FieldId);
            }

            var taken = (await ChoicesAsync(db, field.Id, cancellationToken).ConfigureAwait(false)).Select(choice => choice.NameKey).ToHashSet();
            await RestoreChoicesAsync(db, deleted, taken, cancellationToken).ConfigureAwait(false);
        }

        if (logged is null)
        {
            return Done(field.Id, []);
        }

        var changes = await ReadChangesAsync(db, logged.Id, field.Id, cancellationToken).ConfigureAwait(false);
        var current = (await ReadValuesAsync(db, field.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(item => item.ItemId, item => item.Value);
        var rules = await CustomFieldRules.LoadAsync(db, cancellationToken).ConfigureAwait(false);
        var values = new Dictionary<Id<MediaItem>, CustomFieldValue?>();
        foreach (var change in changes.Where(change => StateOf(current.GetValueOrDefault(change.ItemId)).Fingerprint == change.NewFingerprint))
        {
            if (CustomFieldValue.FromLogValue(change.OldValue) is { } value && rules.CanHold(field.Id, value))
            {
                values[change.ItemId] = rules.WithName(value);
            }
        }

        await CustomFieldRewriter.WriteAsync(db, field.Id, values, UndoOf(logged), timeProvider.GetUtcNow(), progress, cancellationToken).ConfigureAwait(false);
        return Done(field.Id, values.Keys) with { SkippedItems = changes.Count - values.Count };
    }

    private async Task<CustomFieldChangeResult> UndoTypeChangeAsync(
        LibraryDbContext db,
        MetadataLogOperation logged,
        CultureInfo culture,
        IProgress<CustomFieldProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (CustomFieldOperationData.Parse(logged.Detail?.Data) is not { From: { } from, To: { } to } data)
        {
            return NotFound;
        }

        var fieldId = new Id<CustomField>(data.Field);
        if (await FindAsync(db, fieldId, cancellationToken).ConfigureAwait(false) is not { } field || field.Type != to)
        {
            return new CustomFieldChangeResult(CustomFieldChangeStatus.ChangedSince, [], fieldId);
        }

        var oldChoices = await db.CustomFieldChoices.AsNoTracking().Where(row => row.DeletedBy == logged.OperationId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var list = new ChoiceList(oldChoices);
        var items = await ReadValuesAsync(db, fieldId, cancellationToken).ConfigureAwait(false);
        var changes = (await ReadChangesAsync(db, logged.Id, fieldId, cancellationToken).ConfigureAwait(false)).ToDictionary(change => change.ItemId);

        // A value set since is converted, as by a change of the type (D1183).
        var untouched = items.Where(item => changes.TryGetValue(item.ItemId, out var change) && StateOf(item.Value).Fingerprint == change.NewFingerprint)
            .Select(item => item.ItemId).ToHashSet();
        var (values, check) = Convert([.. items.Where(item => !untouched.Contains(item.ItemId))], from, culture, list);
        if (check.NotFitting.Count > 0)
        {
            return new CustomFieldChangeResult(CustomFieldChangeStatus.DoesNotFit, [], fieldId, check);
        }

        // A hidden item's value that didn't fit was cleared, and comes back unless there is a new one.
        var present = items.Select(item => item.ItemId).ToHashSet();
        var names = oldChoices.ToDictionary(choice => choice.Id, choice => choice.Name);

        // The newer value of a hidden or removed item that doesn't fit is lost, so it's reported.
        var skipped = values.Values.Count(value => value is null);
        foreach (var (itemId, change) in changes)
        {
            if (untouched.Contains(itemId) || (!present.Contains(itemId) && change.NewFingerprint == MetadataState.None.Fingerprint))
            {
                var value = CustomFieldValue.FromLogValue(change.OldValue);
                values[itemId] = value?.ChoiceId is { } choice ? CustomFieldValue.FromChoice(choice, names.GetValueOrDefault(choice)) : value;
            }
            else if (!present.Contains(itemId))
            {
                // Cleared since, which stays.
                skipped++;
            }
        }

        var now = timeProvider.GetUtcNow();
        var undo = UndoOf(logged);
        var newChoices = await ChoicesAsync(db, fieldId, cancellationToken).ConfigureAwait(false);
        await DeleteChoicesAsync(db, [.. newChoices.Select(choice => choice.Id)], undo.Id, now, cancellationToken).ConfigureAwait(false);
        await RestoreChoicesAsync(db, oldChoices, [], cancellationToken).ConfigureAwait(false);
        await AddChoicesAsync(db, list.TakeAdded(fieldId, StringComparer.Create(culture, true), LastPosition(oldChoices)), cancellationToken).ConfigureAwait(false);
        await SaveFieldAsync(db, fieldId, field.Name, from, data.Unit, cancellationToken).ConfigureAwait(false);
        await CustomFieldRewriter.WriteAsync(db, fieldId, values, undo, now, progress, cancellationToken).ConfigureAwait(false);
        return Done(fieldId, values.Keys) with { SkippedItems = skipped };
    }

    private static MetadataState StateOf(CustomFieldValue? value) =>
        value is null ? MetadataState.None : new MetadataState(MetadataChangeSource.Edited, value.ToLogValue());
}
