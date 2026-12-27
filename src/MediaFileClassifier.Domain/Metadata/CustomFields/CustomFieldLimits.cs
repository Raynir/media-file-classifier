namespace MediaFileClassifier.Domain.Metadata.CustomFields;

/// <summary>
/// The limits of custom fields (D1190). Those on the number of fields and choices apply to adding by hand only: an
/// import and an undo may go past them.
/// </summary>
public static class CustomFieldLimits
{
    /// <summary>Fields of one library.</summary>
    public const int Fields = 50;

    /// <summary>Characters of a field's name.</summary>
    public const int NameLength = 50;

    /// <summary>Characters of a number's unit.</summary>
    public const int UnitLength = 10;

    /// <summary>Choices of one field.</summary>
    public const int Choices = 200;

    /// <summary>Characters of a choice.</summary>
    public const int ChoiceLength = 100;

    /// <summary>Characters of a text value.</summary>
    public const int TextLength = 10_000;

    /// <summary>Digits of a number, before and after the decimal separator together.</summary>
    public const int NumberDigits = 15;

    /// <summary>The highest rating.</summary>
    public const int MaxRating = 5;
}
