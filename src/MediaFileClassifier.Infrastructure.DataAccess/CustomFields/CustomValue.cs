using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.Infrastructure.DataAccess.CustomFields;

/// <summary>
/// The stored value of an item in a custom field. Numbers, dates and ratings share a column, so one index serves their
/// filters and sorting.
/// </summary>
internal sealed class CustomValue
{
    public required Id<MediaItem> ItemId { get; init; }

    public required Id<CustomField> FieldId { get; init; }

    public required CustomFieldType Type { get; init; }

    public string? Text { get; init; }

    public double? Number { get; init; }

    public Id<CustomFieldChoice>? ChoiceId { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public static CustomValue From(Id<MediaItem> itemId, CustomFieldEntry entry) => new()
    {
        ItemId = itemId,
        FieldId = entry.FieldId,
        Type = entry.Value.Type,
        Text = entry.Value.Text,
        Number = entry.Value.Number,
        ChoiceId = entry.Value.ChoiceId,
        UpdatedAt = entry.UpdatedAt,
    };
}
