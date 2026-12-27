using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.CustomFields;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.History;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Stores the custom fields and rewrites their values when a definition changes (E07-S06).
/// </summary>
/// <param name="connections">Read connections.</param>
/// <param name="writer">The writer.</param>
/// <param name="metadata">Tells the listeners of the metadata about a change.</param>
/// <param name="timeProvider">The clock.</param>
internal sealed partial class CustomFieldRepository(
    LibraryConnectionFactory connections,
    LibraryWriter writer,
    ItemMetadataRepository metadata,
    TimeProvider timeProvider) : ICustomFieldRepository
{
    private static readonly CustomFieldChangeResult NotFound = new(CustomFieldChangeStatus.NotFound, []);

    /// <inheritdoc />
    public Task<IReadOnlyList<CustomFieldDefinition>> GetAllAsync(bool includeDeleted = false, CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<CustomFieldDefinition>>(
            async (db, token) =>
            {
                await using var snapshot = await db.BeginSnapshotAsync(token).ConfigureAwait(false);
                var fields = await db.CustomFields.AsNoTracking().Where(field => includeDeleted || field.DeletedAt == null).ToListAsync(token).ConfigureAwait(false);
                var choices = (await db.CustomFieldChoices.AsNoTracking().Where(choice => includeDeleted || choice.DeletedAt == null).ToListAsync(token).ConfigureAwait(false))
                    .ToLookup(choice => choice.FieldId);
                return
                [
                    .. fields.OrderBy(field => field.Position).ThenBy(field => field.Id.Value)
                        .Select(field => new CustomFieldDefinition(field, [.. InOrder(choices[field.Id])])),
                ];
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<CustomFieldUsage> GetUsageAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync(
            async (db, token) =>
            {
                var counts = await ShownValues(db).GroupBy(value => new { value.FieldId, value.ChoiceId })
                    .Select(group => new { group.Key.FieldId, group.Key.ChoiceId, Count = group.Count() })
                    .ToListAsync(token).ConfigureAwait(false);
                return new CustomFieldUsage(
                    counts.GroupBy(count => count.FieldId).ToDictionary(group => group.Key, group => group.Sum(count => count.Count)),
                    counts.Where(count => count.ChoiceId is not null).ToDictionary(count => count.ChoiceId!.Value, count => count.Count));
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<DeletedCustomField>> GetDeletedAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<DeletedCustomField>>(
            async (db, token) =>
            {
                var rows = await db.CustomFields.AsNoTracking().Where(field => field.DeletedAt != null && field.DeletedBy != null)
                    .Select(field => new
                    {
                        Field = field,
                        Items = db.MetadataLogOperations.Where(operation => operation.OperationId == field.DeletedBy).Select(operation => operation.ItemCount).FirstOrDefault(),
                    })
                    .ToListAsync(token).ConfigureAwait(false);
                return [.. rows.OrderByDescending(row => row.Field.DeletedAt).Select(row => new DeletedCustomField(row.Field, row.Field.DeletedBy!.Value, row.Items))];
            },
            cancellationToken);

    /// <inheritdoc />
    public Task AddAsync(CustomField field, IReadOnlyList<string> choices, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(choices);

        return writer.ExecuteAsync(
            async (db, token) =>
            {
                var last = await db.CustomFields.Where(other => other.DeletedAt == null).MaxAsync(other => (int?)other.Position, token).ConfigureAwait(false);
                db.CustomFields.Add(new CustomField
                {
                    Id = field.Id,
                    Name = field.Name,
                    Type = field.Type,
                    Position = (last ?? -1) + 1,
                    Unit = field.Unit,
                    CreatedAt = field.CreatedAt,
                });
                db.CustomFieldChoices.AddRange(new ChoiceList([], choices).TakeAdded(field.Id, StringComparer.CurrentCulture, -1));
                await db.SaveChangesAsync(token).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<CustomFieldChoice?> AddChoiceAsync(Id<CustomField> fieldId, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await FindAsync(db, fieldId, token).ConfigureAwait(false) is not { Type: CustomFieldType.Choice })
                {
                    return null;
                }

                var choices = await ChoicesAsync(db, fieldId, token).ConfigureAwait(false);
                var list = new ChoiceList(choices, [name]);
                if (list.TakeAdded(fieldId, StringComparer.CurrentCulture, LastPosition(choices)) is not [var added])
                {
                    return choices.Single(choice => choice.NameKey == CustomField.KeyOf(name));
                }

                db.CustomFieldChoices.Add(added);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return added;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task ReorderAsync(IReadOnlyList<Id<CustomField>> fieldIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fieldIds);

        return writer.ExecuteAsync(
            async (db, token) =>
            {
                var existing = (await db.CustomFields.AsNoTracking().Where(field => field.DeletedAt == null).ToListAsync(token).ConfigureAwait(false))
                    .OrderBy(field => field.Position).ThenBy(field => field.Id.Value).Select(field => field.Id).ToList();
                var position = 0;
                foreach (var id in fieldIds.Intersect(existing).Union(existing).ToList())
                {
                    var next = position++;
                    await db.CustomFields.Where(field => field.Id == id).ExecuteUpdateAsync(setters => setters.SetProperty(field => field.Position, next), token).ConfigureAwait(false);
                }
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<CustomFieldTypeCheck> CheckTypeAsync(Id<CustomField> fieldId, CustomFieldType type, CultureInfo culture, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(culture);

        return connections.ReadAsync(
            async (db, token) =>
            {
                await using var snapshot = await db.BeginSnapshotAsync(token).ConfigureAwait(false);

                // A choice field can't get its own choices again: nothing to convert.
                var field = await FindAsync(db, fieldId, token).ConfigureAwait(false);
                var list = new ChoiceList(field?.Type == type ? await ChoicesAsync(db, fieldId, token).ConfigureAwait(false) : []);
                var values = await ReadValuesAsync(db, fieldId, token).ConfigureAwait(false);
                return Convert(values, type, culture, list).Check;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<CustomFieldChangeResult> UpdateAsync(
        CustomFieldUpdate update,
        MetadataOperation operation,
        CultureInfo culture,
        IProgress<CustomFieldProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(culture);

        var result = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await FindAsync(db, update.FieldId, token).ConfigureAwait(false) is not { } field)
                {
                    return NotFound;
                }

                var changed = field.Type == update.Type
                    ? await UpdateChoicesAsync(db, field, update.Choices, progress, token).ConfigureAwait(false)
                    : await ChangeTypeAsync(db, field, update, operation, culture, progress, token).ConfigureAwait(false);
                if (changed.Status == CustomFieldChangeStatus.Done)
                {
                    await SaveFieldAsync(db, field.Id, update.Name, update.Type, update.Type == CustomFieldType.Number ? update.Unit : null, token).ConfigureAwait(false);
                }

                return changed;
            },
            cancellationToken).ConfigureAwait(false);
        return Raise(result);
    }

    /// <inheritdoc />
    public async Task<CustomFieldChangeResult> DeleteAsync(
        Id<CustomField> fieldId,
        MetadataOperation operation,
        IProgress<CustomFieldProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        var result = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await FindAsync(db, fieldId, token).ConfigureAwait(false) is not { } field)
                {
                    return NotFound;
                }

                var now = timeProvider.GetUtcNow();
                var values = (await ReadValuesAsync(db, fieldId, token).ConfigureAwait(false)).ToDictionary(value => value.ItemId, _ => (CustomFieldValue?)null);
                await CustomFieldRewriter.WriteAsync(db, fieldId, values, Describe(operation, field.Name, new CustomFieldOperationData(fieldId.Value)), now, progress, token)
                    .ConfigureAwait(false);

                // The choices go with their field and come back with it.
                await db.CustomFields.Where(row => row.Id == fieldId)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.DeletedAt, now).SetProperty(row => row.DeletedBy, operation.Id), token).ConfigureAwait(false);
                return Done(fieldId, values.Keys);
            },
            cancellationToken).ConfigureAwait(false);
        return Raise(result);
    }

    /// <inheritdoc />
    public async Task<CustomFieldChangeResult> DeleteChoiceAsync(
        Id<CustomFieldChoice> choiceId,
        Id<CustomFieldChoice>? replacementId,
        MetadataOperation operation,
        IProgress<CustomFieldProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        var result = await writer.ExecuteAsync(
            async (db, token) =>
            {
                var choice = await db.CustomFieldChoices.AsNoTracking().SingleOrDefaultAsync(row => row.Id == choiceId && row.DeletedAt == null, token).ConfigureAwait(false);
                if (choice is null || replacementId == choiceId || await FindAsync(db, choice.FieldId, token).ConfigureAwait(false) is not { } field)
                {
                    return NotFound;
                }

                CustomFieldValue? replacement = null;
                if (replacementId is { } id)
                {
                    if ((await ChoicesAsync(db, field.Id, token).ConfigureAwait(false)).Find(row => row.Id == id) is not { } other)
                    {
                        return NotFound;
                    }

                    replacement = CustomFieldValue.FromChoice(other.Id, other.Name);
                }

                var now = timeProvider.GetUtcNow();
                var items = await ItemsOfChoiceAsync(db, choiceId, token).ConfigureAwait(false);
                await CustomFieldRewriter.WriteAsync(
                    db,
                    field.Id,
                    items.ToDictionary(item => item, _ => replacement),
                    Describe(operation, field.Name, new CustomFieldOperationData(field.Id.Value, Choice: choiceId.Value)),
                    now,
                    progress,
                    token).ConfigureAwait(false);
                await DeleteChoicesAsync(db, [choiceId], operation.Id, now, token).ConfigureAwait(false);
                return Done(field.Id, items);
            },
            cancellationToken).ConfigureAwait(false);
        return Raise(result);
    }

    private static CustomFieldChangeResult Done(Id<CustomField> fieldId, IEnumerable<Id<MediaItem>> items) => new(CustomFieldChangeStatus.Done, [.. items], fieldId);

    private static MetadataOperation Describe(MetadataOperation operation, string name, CustomFieldOperationData data) =>
        operation with { Detail = (operation.Detail ?? new MetadataOperationDetail()) with { Name = name, Data = data.ToJson() } };

    private static IOrderedEnumerable<CustomFieldChoice> InOrder(IEnumerable<CustomFieldChoice> choices) =>
        choices.OrderBy(choice => choice.Position).ThenBy(choice => choice.Id.Value);

    private static int LastPosition(IReadOnlyList<CustomFieldChoice> choices) => choices.Count == 0 ? -1 : choices.Max(choice => choice.Position);

    private static Task<CustomField?> FindAsync(LibraryDbContext db, Id<CustomField> fieldId, CancellationToken cancellationToken) =>
        db.CustomFields.AsNoTracking().SingleOrDefaultAsync(field => field.Id == fieldId && field.DeletedAt == null, cancellationToken);

    private static async Task<List<CustomFieldChoice>> ChoicesAsync(LibraryDbContext db, Id<CustomField> fieldId, CancellationToken cancellationToken) =>
        [.. InOrder(await db.CustomFieldChoices.AsNoTracking().Where(choice => choice.FieldId == fieldId && choice.DeletedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false))];

    private static Task<List<Id<MediaItem>>> ItemsOfChoiceAsync(LibraryDbContext db, Id<CustomFieldChoice> choiceId, CancellationToken cancellationToken) =>
        db.CustomValueRows.Where(value => value.ChoiceId == choiceId).Select(value => value.ItemId).ToListAsync(cancellationToken);

    private static IQueryable<CustomValue> ShownValues(LibraryDbContext db) =>
        db.CustomValueRows.Where(value => db.MediaItems.Any(item => item.Id == value.ItemId && item.Status != MediaItemStatus.Excluded)
            && !db.ItemPairs.Any(pair => pair.ItemId == value.ItemId));

    private static async Task<List<FieldItem>> ReadValuesAsync(LibraryDbContext db, Id<CustomField> fieldId, CancellationToken cancellationToken)
    {
        var names = await db.CustomFieldChoices.Where(choice => choice.FieldId == fieldId).Select(choice => new { choice.Id, choice.Name })
            .ToDictionaryAsync(choice => choice.Id, choice => choice.Name, cancellationToken).ConfigureAwait(false);
        var shown = (await ShownValues(db).Where(value => value.FieldId == fieldId).Select(value => value.ItemId).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var rows = await db.CustomValueRows.AsNoTracking().Where(value => value.FieldId == fieldId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. rows.Select(row => (row.ItemId, Value: CustomFieldValue.FromStored(
                    row.Type, row.Text, row.Number, row.ChoiceId, row.ChoiceId is { } choice ? names.GetValueOrDefault(choice) : null)))
                .Where(row => row.Value is not null)
                .Select(row => new FieldItem(row.ItemId, row.Value!, shown.Contains(row.ItemId))),
        ];
    }

    // The value of a hidden or removed item that doesn't fit is cleared: nobody could see it to change it first.
    private static (Dictionary<Id<MediaItem>, CustomFieldValue?> Values, CustomFieldTypeCheck Check) Convert(
        IReadOnlyCollection<FieldItem> items,
        CustomFieldType type,
        CultureInfo culture,
        ChoiceList choices)
    {
        var values = new Dictionary<Id<MediaItem>, CustomFieldValue?>(items.Count);
        List<Id<MediaItem>> notFitting = [];
        int? shownChoices = null;

        // Shown items first, so the spelling of a choice comes from one that can be seen. The choices only the others need
        // don't count against the limit.
        foreach (var item in items.OrderByDescending(item => item.IsShown))
        {
            shownChoices ??= item.IsShown ? (int?)null : choices.Count;
            var value = CustomFieldFormat.Convert(item.Value, type, culture, choices.Get);
            values[item.ItemId] = value;
            if (value is null && item.IsShown)
            {
                notFitting.Add(item.ItemId);
            }
        }

        return (values, new CustomFieldTypeCheck(items.Count(item => item.IsShown), notFitting, type == CustomFieldType.Choice ? shownChoices ?? choices.Count : 0));
    }

    private static Task SaveFieldAsync(LibraryDbContext db, Id<CustomField> fieldId, string name, CustomFieldType type, string? unit, CancellationToken cancellationToken)
    {
        var key = CustomField.KeyOf(name);
        return db.CustomFields.Where(row => row.Id == fieldId).ExecuteUpdateAsync(
            setters => setters.SetProperty(row => row.Name, name).SetProperty(row => row.NameKey, key).SetProperty(row => row.Type, type).SetProperty(row => row.Unit, unit),
            cancellationToken);
    }

    private static Task DeleteChoicesAsync(
        LibraryDbContext db,
        IReadOnlyCollection<Id<CustomFieldChoice>> choiceIds,
        Id<MetadataOperation> operationId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        db.CustomFieldChoices.Where(row => choiceIds.Contains(row.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.DeletedAt, now).SetProperty(row => row.DeletedBy, operationId), cancellationToken);

    private static async Task<CustomFieldChangeResult> UpdateChoicesAsync(
        LibraryDbContext db,
        CustomField field,
        IReadOnlyList<CustomFieldChoiceUpdate> updates,
        IProgress<CustomFieldProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (field.Type != CustomFieldType.Choice)
        {
            return Done(field.Id, []);
        }

        var existing = await ChoicesAsync(db, field.Id, cancellationToken).ConfigureAwait(false);
        var known = existing.ToDictionary(choice => choice.Id);
        List<CustomFieldChoiceUpdate> wanted =
        [
            .. updates.Where(update => update.Id is not { } id || known.ContainsKey(id)),
            .. existing.Where(choice => updates.All(update => update.Id != choice.Id)).Select(choice => new CustomFieldChoiceUpdate(choice.Id, choice.Name)),
        ];

        // Two choices can swap names, which the unique index would refuse half way.
        var renamed = wanted.Where(update => update.Id is { } id && known[id].Name != update.Name).Select(update => update.Id!.Value).ToList();
        foreach (var id in renamed)
        {
            var parked = id.ToString();
            await db.CustomFieldChoices.Where(row => row.Id == id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.NameKey, parked), cancellationToken).ConfigureAwait(false);
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            var (position, name) = (i, wanted[i].Name);
            var key = CustomField.KeyOf(name);
            if (wanted[i].Id is { } id)
            {
                await db.CustomFieldChoices.Where(row => row.Id == id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Name, name).SetProperty(row => row.NameKey, key).SetProperty(row => row.Position, position), cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                db.CustomFieldChoices.Add(new CustomFieldChoice { Id = Id<CustomFieldChoice>.New(), FieldId = field.Id, Name = name, Position = position });
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        db.ChangeTracker.Clear();

        // The items point to the choice, so only the search text has the old name.
        var items = await db.CustomValueRows.Where(value => value.ChoiceId != null && renamed.Contains(value.ChoiceId.Value)).Select(value => value.ItemId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        await CustomFieldRewriter.RefreshSearchTextAsync(db, items, progress, cancellationToken).ConfigureAwait(false);
        return Done(field.Id, items);
    }

    private async Task<CustomFieldChangeResult> ChangeTypeAsync(
        LibraryDbContext db,
        CustomField field,
        CustomFieldUpdate update,
        MetadataOperation operation,
        CultureInfo culture,
        IProgress<CustomFieldProgress>? progress,
        CancellationToken cancellationToken)
    {
        var choices = new ChoiceList([], update.Type == CustomFieldType.Choice ? update.Choices.Select(choice => choice.Name) : []);
        var (values, check) = Convert(await ReadValuesAsync(db, field.Id, cancellationToken).ConfigureAwait(false), update.Type, culture, choices);
        if (!check.Fits)
        {
            return new CustomFieldChangeResult(CustomFieldChangeStatus.DoesNotFit, [], field.Id, check);
        }

        var now = timeProvider.GetUtcNow();
        var old = await ChoicesAsync(db, field.Id, cancellationToken).ConfigureAwait(false);
        await DeleteChoicesAsync(db, [.. old.Select(choice => choice.Id)], operation.Id, now, cancellationToken).ConfigureAwait(false);
        await AddChoicesAsync(db, choices.TakeAdded(field.Id, StringComparer.Create(culture, true), -1), cancellationToken).ConfigureAwait(false);
        var described = Describe(operation, update.Name, new CustomFieldOperationData(field.Id.Value, field.Type, update.Type, field.Unit));
        await CustomFieldRewriter.WriteAsync(db, field.Id, values, described, now, progress, cancellationToken).ConfigureAwait(false);
        if (values.Count == 0 && old.Count > 0)
        {
            // Nothing else would tell the undo what the choices were part of.
            await MetadataChangeLog.AddWithoutItemsAsync(db, described, now, cancellationToken).ConfigureAwait(false);
        }

        return Done(field.Id, values.Keys);
    }

    private static async Task AddChoicesAsync(LibraryDbContext db, IReadOnlyList<CustomFieldChoice> choices, CancellationToken cancellationToken)
    {
        db.CustomFieldChoices.AddRange(choices);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        db.ChangeTracker.Clear();
    }

    private CustomFieldChangeResult Raise(CustomFieldChangeResult result)
    {
        if (result.ChangedItemIds.Count > 0)
        {
            metadata.RaiseChanged();
        }

        return result;
    }

    private sealed record FieldItem(Id<MediaItem> ItemId, CustomFieldValue Value, bool IsShown);
}
