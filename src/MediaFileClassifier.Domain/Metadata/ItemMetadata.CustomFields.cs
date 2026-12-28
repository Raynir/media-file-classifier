using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.Domain.Metadata;

/// <content>
/// The item's values of the library's custom fields (E07-S06), which are part of the user layer.
/// </content>
public sealed partial class ItemMetadata
{
    private readonly Dictionary<Id<CustomField>, CustomFieldEntry> customValues = [];

    /// <summary>
    /// Gets the values of custom fields, in no particular order.
    /// </summary>
    public IReadOnlyCollection<CustomFieldEntry> CustomValues => customValues.Values;

    /// <summary>
    /// Gets a value indicating whether a custom value was set or removed since the metadata was read, so that other writes
    /// can leave the stored ones alone.
    /// </summary>
    public bool CustomValuesChanged { get; private set; }

    /// <summary>
    /// Gets the value of a custom field.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns>The value, or <see langword="null"/>.</returns>
    public CustomFieldValue? GetCustomValue(Id<CustomField> field) => customValues.GetValueOrDefault(field)?.Value;

    /// <summary>
    /// Sets or removes the value of a custom field. The caller makes sure that it's of the field's type.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <param name="value">The value; <see langword="null"/> removes it.</param>
    /// <param name="now">The time of the change.</param>
    /// <returns>Whether the item changed.</returns>
    public bool SetCustomValue(Id<CustomField> field, CustomFieldValue? value, DateTimeOffset now)
    {
        if (GetCustomValue(field) == value)
        {
            return false;
        }

        CustomValuesChanged = true;
        if (value is null)
        {
            customValues.Remove(field);
        }
        else
        {
            customValues[field] = new CustomFieldEntry(field, value, now);
        }

        return true;
    }

    /// <summary>
    /// Replaces the values of all custom fields.
    /// </summary>
    /// <param name="values">The new values.</param>
    public void ReplaceCustomValues(IEnumerable<CustomFieldEntry> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        // Copied first: the values can come from this item.
        List<CustomFieldEntry> replaced = [.. values];
        CustomValuesChanged |= replaced.Count != customValues.Count || replaced.Any(entry => GetCustomValue(entry.FieldId) != entry.Value);
        customValues.Clear();
        foreach (var value in replaced)
        {
            customValues[value.FieldId] = value;
        }
    }
}
