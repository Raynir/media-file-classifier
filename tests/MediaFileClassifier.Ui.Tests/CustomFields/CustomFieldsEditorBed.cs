using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.CustomFields.GetCustomFields;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.GetBulkMetadata;
using MediaFileClassifier.UseCases.Metadata.GetItemMetadata;

namespace MediaFileClassifier.Ui.Tests.CustomFields;

/// <summary>
/// A library with a custom field of every type, one item and a selection, for the editors' "My fields" tests.
/// </summary>
internal sealed class FieldsSender : FakeSender
{
    public Id<MediaItem> Item { get; } = Id<MediaItem>.New();

    public List<CustomFieldDefinition> Fields { get; } =
    [
        Definition("Source", CustomFieldType.Text, 0),
        Definition("Distance", CustomFieldType.Number, 1, unit: "km"),
        Definition("Taken over on", CustomFieldType.Date, 2),
        Definition("Event", CustomFieldType.Choice, 3, choices: ["Wedding", "Birthday"]),
        Definition("Rating", CustomFieldType.Rating, 4),
    ];

    public Dictionary<Id<CustomField>, CustomFieldValue> Values { get; } = [];

    public Dictionary<Id<CustomField>, BulkCustomFieldView> Bulk { get; } = [];

    public List<EditMetadataCommand> Edits { get; } = [];

    public Id<CustomField> Id(string name) => Fields.Single(field => field.Field.Name == name).Field.Id;

    protected override object? Handle(object request) => request switch
    {
        GetCustomFieldsQuery => new CustomFieldsView([.. Fields], null!, []),
        GetItemMetadataQuery => new ItemMetadataView(
            Item,
            [.. DescriptiveFields.All.Select(field => new FieldMetadataView(field, null, null, null, null, null))],
            [],
            [],
            false)
        {
            CustomValues = new Dictionary<Id<CustomField>, CustomFieldValue>(Values),
        },
        GetBulkMetadataQuery query => new BulkMetadataView(
            query.ItemIds.Count,
            [.. DescriptiveFields.All.Select(field => new BulkFieldView(field, null, false, 0, 0, 0, 0))],
            [])
        {
            CustomFields = new Dictionary<Id<CustomField>, BulkCustomFieldView>(Bulk),
        },
        EditMetadataCommand edit => Save(edit),
        _ => base.Handle(request),
    };

    private static CustomFieldDefinition Definition(string name, CustomFieldType type, int position, string? unit = null, params string[] choices)
    {
        var id = Id<CustomField>.New();
        return new CustomFieldDefinition(
            new CustomField { Id = id, Name = name, Type = type, Position = position, Unit = unit, CreatedAt = DateTimeOffset.UnixEpoch },
            [.. choices.Select((choice, index) => new CustomFieldChoice { Id = Id<CustomFieldChoice>.New(), FieldId = id, Name = choice, Position = index })]);
    }

    private EditMetadataResult Save(EditMetadataCommand edit)
    {
        Edits.Add(edit);
        return new EditMetadataResult([.. edit.ItemIds], null);
    }
}
