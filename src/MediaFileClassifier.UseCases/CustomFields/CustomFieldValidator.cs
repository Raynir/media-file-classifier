using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.LibraryPackages.FlatExport;

namespace MediaFileClassifier.UseCases.CustomFields;

/// <summary>
/// Checks the names, units and choices the user types (D1190).
/// </summary>
public static class CustomFieldValidator
{
    private static readonly HashSet<string> BuiltInNames =
    [
        .. FlatExportWriter.Columns.Concat(Enum.GetNames<DescriptiveField>()).Append("Transcript").Append("OCR").SelectMany(name => new[] { name, name.Replace('_', ' ') })
            .Select(CustomField.KeyOf),
    ];

    /// <summary>
    /// Tells whether a name belongs to a built-in field or a column of the CSV export. The UI also checks the names it
    /// shows, which can be translated.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether it does.</returns>
    public static bool IsBuiltIn(string name) => BuiltInNames.Contains(CustomField.KeyOf(name));

    /// <summary>
    /// Checks a field's name and unit.
    /// </summary>
    /// <param name="name">The trimmed name.</param>
    /// <param name="unit">The trimmed unit.</param>
    /// <param name="fieldId">The field that gets them, or <see langword="null"/> for a new one.</param>
    /// <param name="existing">The library's fields.</param>
    /// <returns>The error, or <see langword="null"/>.</returns>
    public static CustomFieldResult? CheckField(string name, string? unit, Id<CustomField>? fieldId, IReadOnlyList<CustomFieldDefinition> existing)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(existing);

        var key = CustomField.KeyOf(name);
        if (name.Length == 0)
        {
            return new CustomFieldResult(CustomFieldErrorCode.NameEmpty);
        }

        if (name.Length > CustomFieldLimits.NameLength)
        {
            return new CustomFieldResult(CustomFieldErrorCode.NameTooLong) { Name = name, Limit = CustomFieldLimits.NameLength };
        }

        if (name.Any(character => character is ',' or ';' or ':' || char.IsControl(character)))
        {
            return new CustomFieldResult(CustomFieldErrorCode.NameInvalidCharacter) { Name = name };
        }

        if (IsBuiltIn(name))
        {
            return new CustomFieldResult(CustomFieldErrorCode.NameBuiltIn) { Name = name };
        }

        if (existing.FirstOrDefault(other => other.Field.Id != fieldId && other.Field.NameKey == key) is { } taken)
        {
            return new CustomFieldResult(CustomFieldErrorCode.NameTaken) { Name = taken.Field.Name };
        }

        return unit?.Length > CustomFieldLimits.UnitLength ? new CustomFieldResult(CustomFieldErrorCode.UnitTooLong) { Limit = CustomFieldLimits.UnitLength } : null;
    }

    /// <summary>
    /// Checks the whole list of a field's choices.
    /// </summary>
    /// <param name="names">The trimmed names.</param>
    /// <param name="existing">The number of choices the field has. A list that isn't longer is never too long, since an import can go past the limit.</param>
    /// <returns>The error, or <see langword="null"/>.</returns>
    public static CustomFieldResult? CheckChoices(IReadOnlyList<string> names, int existing)
    {
        ArgumentNullException.ThrowIfNull(names);

        HashSet<string> seen = [];
        foreach (var name in names)
        {
            CustomFieldErrorCode? error = name switch
            {
                _ when string.IsNullOrWhiteSpace(name) => CustomFieldErrorCode.ChoiceEmpty,
                { Length: > CustomFieldLimits.ChoiceLength } => CustomFieldErrorCode.ChoiceTooLong,
                _ when !CustomFieldFormat.IsChoiceName(name) => CustomFieldErrorCode.ChoiceInvalidCharacter,
                _ when !seen.Add(CustomField.KeyOf(name)) => CustomFieldErrorCode.ChoiceTaken,
                _ => null,
            };
            if (error is not null)
            {
                return new CustomFieldResult(error) { Name = name, Limit = error == CustomFieldErrorCode.ChoiceTooLong ? CustomFieldLimits.ChoiceLength : null };
            }
        }

        return names.Count > Math.Max(existing, CustomFieldLimits.Choices)
            ? new CustomFieldResult(CustomFieldErrorCode.TooManyChoices) { Limit = CustomFieldLimits.Choices }
            : null;
    }
}
