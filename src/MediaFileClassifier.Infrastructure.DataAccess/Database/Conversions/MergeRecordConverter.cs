using System.Text.Json;
using System.Text.Json.Serialization;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;

/// <summary>
/// Stores a <see cref="MetadataMergeRecord"/> of the duplicate resolution log (E12-S04) as JSON. Fields are stored by
/// name, so the record stays readable when the enum gains members; an unknown field name is dropped on reading.
/// </summary>
internal sealed class MergeRecordConverter()
    : ValueConverter<MetadataMergeRecord?, string?>(record => ToJson(record), json => FromJson(json))
{
    /// <summary>
    /// Writes a record as JSON.
    /// </summary>
    /// <param name="record">The record.</param>
    /// <returns>Its JSON, or <see langword="null"/> for no record.</returns>
    public static string? ToJson(MetadataMergeRecord? record) => record is null
        ? null
        : JsonSerializer.Serialize(
            new MergeRecordJson(
                [.. record.AddedTags.Select(tag => tag.Value)],
                [.. record.UnrejectedTags.Select(tag => tag.Value)],
                [.. record.Fields.Select(field => new MergedFieldJson(field.Field.ToString(), ToJson(field.Before), ToJson(field.After)!))],
                record.FavoriteAdded,
                record.AddedCollections.Count == 0 ? null : [.. record.AddedCollections.Select(id => id.ToString())],
                record.PairItems.Count == 0 ? null : [.. record.PairItems.Select(id => id.ToString())],
                record.CustomValues.Count == 0
                    ? null
                    : [.. record.CustomValues.Select(value => new MergedCustomValueJson(value.FieldId.ToString(), value.Value.ToLogValue().Text, value.UpdatedAt))]),
            MergeRecordJsonContext.Default.MergeRecordJson);

    /// <summary>
    /// Reads a record from JSON.
    /// </summary>
    /// <param name="json">The JSON.</param>
    /// <returns>The record, or <see langword="null"/> for none.</returns>
    public static MetadataMergeRecord? FromJson(string? json)
    {
        if (string.IsNullOrEmpty(json) || JsonSerializer.Deserialize(json, MergeRecordJsonContext.Default.MergeRecordJson) is not { } stored)
        {
            return null;
        }

        List<MergedFieldChange> fields = [];
        foreach (var field in stored.Fields ?? [])
        {
            if (Enum.TryParse<DescriptiveField>(field.Field, out var name) && FromJson(field.After) is { } after)
            {
                fields.Add(new MergedFieldChange(name, FromJson(field.Before), after));
            }
        }

        return new MetadataMergeRecord(
            [.. (stored.AddedTags ?? []).Select(TagName.From)],
            [.. (stored.UnrejectedTags ?? []).Select(TagName.From)],
            fields,
            stored.FavoriteAdded)
        {
            AddedCollections = [.. (stored.AddedCollections ?? []).Select(Id<Collection>.Parse)],
            PairItems = [.. (stored.PairItems ?? []).Select(Id<MediaItem>.Parse)],
            CustomValues =
            [
                .. (stored.CustomValues ?? [])
                    .Select(value => (Id: Id<CustomField>.Parse(value.Field), Value: CustomFieldValue.FromLogValue(FieldValue.FromText(value.Value)), value.At))
                    .Where(value => value.Value is not null)
                    .Select(value => new CustomFieldEntry(value.Id, value.Value!, value.At)),
            ],
        };
    }

    private static FieldValueJson? ToJson(FieldValue? value) =>
        value is null ? null : new FieldValueJson(value.IsList, [.. value.Items], value.OtherForm);

    private static FieldValue? FromJson(FieldValueJson? value) => value switch
    {
        null or { Items: null or [] } => null,
        { List: true } => FieldValue.FromList(value.Items),
        _ => FieldValue.FromText(value.Items[0]).WithOtherForm(value.Other),
    };
}

/// <summary>
/// Compares merge records by their JSON, since the record holds lists.
/// </summary>
internal sealed class MergeRecordComparer()
    : ValueComparer<MetadataMergeRecord?>(
        (left, right) => MergeRecordConverter.ToJson(left) == MergeRecordConverter.ToJson(right),
        record => (MergeRecordConverter.ToJson(record) ?? string.Empty).GetHashCode(StringComparison.Ordinal),
        record => MergeRecordConverter.FromJson(MergeRecordConverter.ToJson(record)));

/// <summary>
/// Stored shape of a <see cref="MetadataMergeRecord"/>.
/// </summary>
/// <param name="AddedTags">The tags added.</param>
/// <param name="UnrejectedTags">The added tags that had been rejected.</param>
/// <param name="Fields">The fields set.</param>
/// <param name="FavoriteAdded">Whether the keeper was marked favorite.</param>
/// <param name="AddedCollections">The collections the keeper was added to; missing in entries written before schema 26.</param>
/// <param name="PairItems">The files of the keeper's pair; missing when it had none, and in entries written before 1.9.0.</param>
/// <param name="CustomValues">The values of custom fields added; missing when there were none, and in entries written before 1.10.0.</param>
internal sealed record MergeRecordJson(
    string[]? AddedTags,
    string[]? UnrejectedTags,
    MergedFieldJson[]? Fields,
    bool FavoriteAdded,
    string[]? AddedCollections = null,
    string[]? PairItems = null,
    MergedCustomValueJson[]? CustomValues = null);

/// <summary>
/// Stored shape of a custom value a merge added.
/// </summary>
/// <param name="Field">The field's ID.</param>
/// <param name="Value">The value as the edit history stores it.</param>
/// <param name="At">When it was set.</param>
internal sealed record MergedCustomValueJson(string Field, string Value, DateTimeOffset At);

/// <summary>
/// Stored shape of a <see cref="MergedFieldChange"/>.
/// </summary>
/// <param name="Field">The field's name.</param>
/// <param name="Before">The value before.</param>
/// <param name="After">The value the merge set.</param>
internal sealed record MergedFieldJson(string Field, FieldValueJson? Before, FieldValueJson? After);

/// <summary>
/// Stored shape of a <see cref="FieldValue"/> inside a merge record.
/// </summary>
/// <param name="List">Whether it is a list.</param>
/// <param name="Items">Its items; a text has one.</param>
/// <param name="Other">A text's other-language form.</param>
internal sealed record FieldValueJson(bool List, string[]? Items, string? Other);

/// <summary>
/// Source-generated JSON serialization of merge records (no reflection, D004).
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MergeRecordJson))]
internal sealed partial class MergeRecordJsonContext : JsonSerializerContext;
