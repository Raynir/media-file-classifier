using System.Globalization;
using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Domain.Metadata.CustomFields;

/// <summary>
/// A value of a custom field. There is no empty value: a field without one has no value at all.
/// </summary>
public sealed record CustomFieldValue
{
    private const double NumberBound = 1e15;

    private CustomFieldValue(CustomFieldType type) => Type = type;

    /// <summary>
    /// Gets the type.
    /// </summary>
    public CustomFieldType Type { get; }

    /// <summary>
    /// Gets the text of a text value.
    /// </summary>
    public string? Text { get; private init; }

    /// <summary>
    /// Gets what a number, date or rating is stored, filtered and sorted as. A date is its <see cref="DateOnly.DayNumber"/>.
    /// </summary>
    public double? Number { get; private init; }

    /// <summary>
    /// Gets the chosen value.
    /// </summary>
    public Id<CustomFieldChoice>? ChoiceId { get; private init; }

    /// <summary>
    /// Gets the choice's name when the value was read. It isn't part of the value: two values with the same choice are equal.
    /// </summary>
    public string? ChoiceName { get; private init; }

    /// <summary>
    /// Gets the day of a date.
    /// </summary>
    public DateOnly? Date => Type == CustomFieldType.Date ? DateOnly.FromDayNumber((int)Number!.Value) : null;

    /// <summary>
    /// Gets the stars of a rating.
    /// </summary>
    public int? Rating => Type == CustomFieldType.Rating ? (int)Number!.Value : null;

    /// <summary>
    /// Gets the text full-text search finds the item by; only texts and choices have one (D1190).
    /// </summary>
    public string? SearchText => Text ?? ChoiceName;

    /// <summary>
    /// Creates a text.
    /// </summary>
    /// <param name="text">The text, which is trimmed.</param>
    /// <returns>The value.</returns>
    public static CustomFieldValue FromText(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        return new CustomFieldValue(CustomFieldType.Text) { Text = text.Trim() };
    }

    /// <summary>
    /// Creates a number, rounded to <see cref="CustomFieldLimits.NumberDigits"/> digits.
    /// </summary>
    /// <param name="number">The number.</param>
    /// <returns>The value.</returns>
    public static CustomFieldValue FromNumber(double number)
    {
        if (!IsNumber(number))
        {
            throw new ArgumentOutOfRangeException(nameof(number), number, "Not a number a field can hold.");
        }

        // The conversion to decimal keeps 15 significant digits; adding zero turns -0 into 0.
        return new CustomFieldValue(CustomFieldType.Number) { Number = (double)Math.Round((decimal)number, CustomFieldLimits.NumberDigits) + 0.0 };
    }

    /// <summary>
    /// Creates a date.
    /// </summary>
    /// <param name="date">The day.</param>
    /// <returns>The value.</returns>
    public static CustomFieldValue FromDate(DateOnly date) => new(CustomFieldType.Date) { Number = date.DayNumber };

    /// <summary>
    /// Creates a choice.
    /// </summary>
    /// <param name="choiceId">The choice.</param>
    /// <param name="name">Its name, if known.</param>
    /// <returns>The value.</returns>
    public static CustomFieldValue FromChoice(Id<CustomFieldChoice> choiceId, string? name = null) =>
        new(CustomFieldType.Choice) { ChoiceId = choiceId, ChoiceName = name };

    /// <summary>
    /// Creates a rating.
    /// </summary>
    /// <param name="stars">1 to 5 stars.</param>
    /// <returns>The value.</returns>
    public static CustomFieldValue FromRating(int stars)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(stars, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(stars, CustomFieldLimits.MaxRating);

        return new CustomFieldValue(CustomFieldType.Rating) { Number = stars };
    }

    /// <summary>
    /// Reads a value from its stored columns.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="text">The text.</param>
    /// <param name="number">The number.</param>
    /// <param name="choiceId">The choice.</param>
    /// <param name="choiceName">The choice's name.</param>
    /// <returns>The value, or <see langword="null"/> when the columns hold none of this type.</returns>
    public static CustomFieldValue? FromStored(CustomFieldType type, string? text, double? number, Id<CustomFieldChoice>? choiceId, string? choiceName) => type switch
    {
        CustomFieldType.Text when !string.IsNullOrWhiteSpace(text) => FromText(text),
        CustomFieldType.Number when number is { } value && IsNumber(value) => FromNumber(value),
        CustomFieldType.Date when number is >= 0 and <= 3_652_058 => FromDate(DateOnly.FromDayNumber((int)number.Value)),
        CustomFieldType.Choice when choiceId is { } choice => FromChoice(choice, choiceName),
        CustomFieldType.Rating when number is >= 1 and <= CustomFieldLimits.MaxRating => FromRating((int)number.Value),
        _ => null,
    };

    /// <summary>
    /// Reads a value that <see cref="ToLogValue"/> wrote.
    /// </summary>
    /// <param name="logged">The logged value.</param>
    /// <returns>The value, or <see langword="null"/> when it can't be read.</returns>
    public static CustomFieldValue? FromLogValue(FieldValue? logged)
    {
        if (logged is null || logged.IsList || logged.Text.IndexOf(':', StringComparison.Ordinal) is not (> 0 and var cut)
            || !Enum.TryParse<CustomFieldType>(logged.Text.AsSpan(0, cut), out var type))
        {
            return null;
        }

        var text = logged.Text[(cut + 1)..];
        return type switch
        {
            CustomFieldType.Choice => Guid.TryParse(text, out var id) ? FromChoice(new Id<CustomFieldChoice>(id)) : null,
            CustomFieldType.Text => FromStored(type, text, null, null, null),
            _ => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? FromStored(type, null, number, null, null) : null,
        };
    }

    /// <summary>
    /// Writes the value for the edit history, with its type, so that it can be read after the field's type changed. A
    /// choice is its ID: renaming it is no change of the item.
    /// </summary>
    /// <returns>The value to log.</returns>
    public FieldValue ToLogValue() => FieldValue.FromText(string.Create(
        CultureInfo.InvariantCulture,
        $"{Type}:{Text ?? ChoiceId?.ToString() ?? Number!.Value.ToString("R", CultureInfo.InvariantCulture)}"));

    /// <inheritdoc />
    public bool Equals(CustomFieldValue? other) =>
        other is not null && Type == other.Type && string.Equals(Text, other.Text, StringComparison.Ordinal) && Number.Equals(other.Number) && ChoiceId == other.ChoiceId;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Type, Text, Number, ChoiceId);

    private static bool IsNumber(double number) => double.IsFinite(number) && Math.Abs(number) < NumberBound;
}

/// <summary>
/// The value an item has in one custom field. It's always the user's (E07-S06): typed, imported or merged from a duplicate.
/// </summary>
/// <param name="FieldId">The field.</param>
/// <param name="Value">The value.</param>
/// <param name="UpdatedAt">When the user set it.</param>
public sealed record CustomFieldEntry(Id<CustomField> FieldId, CustomFieldValue Value, DateTimeOffset UpdatedAt);
