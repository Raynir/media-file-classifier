namespace MediaFileClassifier.Domain.Metadata.CustomFields;

/// <summary>
/// The type of a custom field's values (E07-S06). The numbers are stored, so never renumber them.
/// </summary>
public enum CustomFieldType
{
    /// <summary>Words and notes of several lines, in full-text search.</summary>
    Text = 0,

    /// <summary>A number with an optional unit that is only shown.</summary>
    Number = 1,

    /// <summary>A day without a time.</summary>
    Date = 2,

    /// <summary>One value of the field's own list.</summary>
    Choice = 3,

    /// <summary>1 to 5 whole stars (D1187).</summary>
    Rating = 4,
}
