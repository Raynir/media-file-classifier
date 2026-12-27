using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.CustomFields;

/// <summary>
/// Reads and writes the values of custom fields as a part of an item's metadata.
/// </summary>
internal static class CustomValueStore
{
    /// <summary>
    /// Reads the values of items, with the names of their choices.
    /// </summary>
    /// <param name="db">The library.</param>
    /// <param name="itemIds">The items, at most one batch.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The values by item.</returns>
    public static async Task<ILookup<Id<MediaItem>, CustomFieldEntry>> LoadAsync(
        LibraryDbContext db,
        IReadOnlyCollection<Id<MediaItem>> itemIds,
        CancellationToken cancellationToken)
    {
        var rows = await (
            from value in db.CustomValueRows.AsNoTracking()
            where itemIds.Contains(value.ItemId)
            join choice in db.CustomFieldChoices on value.ChoiceId equals (Id<CustomFieldChoice>?)choice.Id into choices
            from choice in choices.DefaultIfEmpty()
            select new { Row = value, Choice = choice == null ? null : choice.Name }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows
            .Select(row => (row.Row, Value: CustomFieldValue.FromStored(row.Row.Type, row.Row.Text, row.Row.Number, row.Row.ChoiceId, row.Choice)))
            .Where(row => row.Value is not null)
            .ToLookup(row => row.Row.ItemId, row => new CustomFieldEntry(row.Row.FieldId, row.Value!, row.Row.UpdatedAt));
    }

    /// <summary>
    /// Writes the values of an item, if they were changed. A value that its field can't hold, since the field was deleted
    /// or changed after the caller read it, isn't written: the stored value stays.
    /// </summary>
    /// <param name="db">The library.</param>
    /// <param name="metadata">The changed metadata, which gets what is really written.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the values are added to the context.</returns>
    public static async Task ReplaceAsync(LibraryDbContext db, ItemMetadata metadata, CancellationToken cancellationToken)
    {
        if (!metadata.CustomValuesChanged)
        {
            return;
        }

        var itemId = metadata.ItemId;
        var definitions = await CustomFieldRules.LoadAsync(db, metadata.CustomValues, cancellationToken).ConfigureAwait(false);
        if (metadata.CustomValues.Any(entry => !definitions.CanHold(entry.FieldId, entry.Value)))
        {
            var stored = (await LoadAsync(db, [itemId], cancellationToken).ConfigureAwait(false))[itemId].ToDictionary(entry => entry.FieldId);
            metadata.ReplaceCustomValues(
                [.. metadata.CustomValues.Select(entry => definitions.CanHold(entry.FieldId, entry.Value) ? entry : stored.GetValueOrDefault(entry.FieldId)).OfType<CustomFieldEntry>()]);
        }

        // An edit names a choice by its ID; the search text needs its name.
        metadata.ReplaceCustomValues([.. metadata.CustomValues.Select(entry => entry with { Value = definitions.WithName(entry.Value) })]);

        await db.CustomValueRows.Where(value => value.ItemId == itemId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        db.CustomValueRows.AddRange(metadata.CustomValues.Select(entry => CustomValue.From(itemId, entry)));
    }
}

/// <summary>
/// What the fields of the library can hold at the moment of a write.
/// </summary>
internal sealed class CustomFieldRules
{
    private readonly Dictionary<Id<CustomField>, CustomFieldType> types;
    private readonly Dictionary<Id<CustomFieldChoice>, (Id<CustomField> Field, string Name)> choices;

    private CustomFieldRules(
        Dictionary<Id<CustomField>, CustomFieldType> types,
        Dictionary<Id<CustomFieldChoice>, (Id<CustomField> Field, string Name)> choices)
    {
        this.types = types;
        this.choices = choices;
    }

    /// <summary>
    /// Reads the fields and choices that aren't deleted.
    /// </summary>
    /// <param name="db">The library.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The rules.</returns>
    public static async Task<CustomFieldRules> LoadAsync(LibraryDbContext db, CancellationToken cancellationToken)
    {
        var fields = await db.CustomFields.Where(field => field.DeletedAt == null).Select(field => new { field.Id, field.Type })
            .ToDictionaryAsync(field => field.Id, field => field.Type, cancellationToken).ConfigureAwait(false);
        var choices = await db.CustomFieldChoices.Where(choice => choice.DeletedAt == null).Select(choice => new { choice.Id, choice.FieldId, choice.Name })
            .ToDictionaryAsync(choice => choice.Id, choice => (choice.FieldId, choice.Name), cancellationToken).ConfigureAwait(false);
        return new CustomFieldRules(fields, choices);
    }

    /// <summary>
    /// Reads only the fields and choices that some values name: an import asks for every item.
    /// </summary>
    /// <param name="db">The library.</param>
    /// <param name="values">The values.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The rules for these values.</returns>
    public static async Task<CustomFieldRules> LoadAsync(LibraryDbContext db, IReadOnlyCollection<CustomFieldEntry> values, CancellationToken cancellationToken)
    {
        var fieldIds = values.Select(entry => entry.FieldId).ToList();
        var choiceIds = values.Select(entry => entry.Value.ChoiceId).OfType<Id<CustomFieldChoice>>().ToList();
        var fields = await db.CustomFields.Where(field => field.DeletedAt == null && fieldIds.Contains(field.Id)).Select(field => new { field.Id, field.Type })
            .ToDictionaryAsync(field => field.Id, field => field.Type, cancellationToken).ConfigureAwait(false);
        var choices = choiceIds.Count == 0
            ? []
            : await db.CustomFieldChoices.Where(choice => choice.DeletedAt == null && choiceIds.Contains(choice.Id)).Select(choice => new { choice.Id, choice.FieldId, choice.Name })
                .ToDictionaryAsync(choice => choice.Id, choice => (choice.FieldId, choice.Name), cancellationToken).ConfigureAwait(false);
        return new CustomFieldRules(fields, choices);
    }

    /// <summary>
    /// Tells whether a field exists and can hold a value.
    /// </summary>
    /// <param name="fieldId">The field.</param>
    /// <param name="value">The value.</param>
    /// <returns>Whether it can.</returns>
    public bool CanHold(Id<CustomField> fieldId, CustomFieldValue value) =>
        types.TryGetValue(fieldId, out var type) && type == value.Type
        && (value.ChoiceId is not { } choice || (choices.TryGetValue(choice, out var known) && known.Field == fieldId));

    /// <summary>
    /// Gives a choice the name it has now.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The value with the name.</returns>
    public CustomFieldValue WithName(CustomFieldValue value) =>
        value.ChoiceId is { } choice && choices.TryGetValue(choice, out var known) ? CustomFieldValue.FromChoice(choice, known.Name) : value;
}
