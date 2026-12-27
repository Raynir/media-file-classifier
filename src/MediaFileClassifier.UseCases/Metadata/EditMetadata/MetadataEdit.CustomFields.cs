using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.UseCases.Metadata.EditMetadata;

/// <content>
/// Edits of custom fields (E07-S06).
/// </content>
public abstract partial record MetadataEdit
{
    /// <summary>
    /// Gets the custom field the edit changes, or <see langword="null"/>.
    /// </summary>
    internal virtual Id<CustomField>? ChangedCustomField => null;

    /// <summary>
    /// Sets the value of a custom field, or removes it.
    /// </summary>
    /// <param name="FieldId">The field.</param>
    /// <param name="Value">The value, of the field's type; <see langword="null"/> removes it.</param>
    public sealed record SetCustomField(Id<CustomField> FieldId, CustomFieldValue? Value) : MetadataEdit
    {
        internal override Id<CustomField>? ChangedCustomField => FieldId;

        internal override bool ApplyTo(ItemMetadata metadata, DateTimeOffset now) => metadata.SetCustomValue(FieldId, Value, now);
    }

    /// <summary>
    /// Sets a choice by its text. A new one is added to the field with the edit (D1188).
    /// </summary>
    /// <param name="FieldId">The choice field.</param>
    /// <param name="Name">The choice's text.</param>
    public sealed record SetCustomChoice(Id<CustomField> FieldId, string Name) : MetadataEdit
    {
        internal override Id<CustomField>? ChangedCustomField => FieldId;

        // The command puts a SetCustomField with the choice in its place before it writes.
        internal override bool ApplyTo(ItemMetadata metadata, DateTimeOffset now) => false;
    }
}
