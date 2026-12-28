using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.UseCases.CustomFields;

/// <summary>
/// Why a change of a custom field was refused.
/// </summary>
public enum CustomFieldErrorCode
{
    /// <summary>The name is empty.</summary>
    NameEmpty,

    /// <summary>The name is too long.</summary>
    NameTooLong,

    /// <summary>The name has a comma, semicolon, colon or control character.</summary>
    NameInvalidCharacter,

    /// <summary>The name is that of a built-in field.</summary>
    NameBuiltIn,

    /// <summary>Another field has the name.</summary>
    NameTaken,

    /// <summary>The library has as many fields as it can.</summary>
    TooManyFields,

    /// <summary>The unit is too long.</summary>
    UnitTooLong,

    /// <summary>A choice is empty.</summary>
    ChoiceEmpty,

    /// <summary>A choice is too long.</summary>
    ChoiceTooLong,

    /// <summary>A choice has a line break or another control character.</summary>
    ChoiceInvalidCharacter,

    /// <summary>A choice is in the list twice.</summary>
    ChoiceTaken,

    /// <summary>The field has as many choices as it can.</summary>
    TooManyChoices,

    /// <summary>Some values don't fit the type; <see cref="CustomFieldResult.Check"/> has them.</summary>
    DoesNotFit,

    /// <summary>A metadata import runs, and fields can't be changed meanwhile.</summary>
    ImportRunning,

    /// <summary>The field, choice or operation doesn't exist, or was undone already.</summary>
    NotFound,

    /// <summary>The field was deleted or got another type since the operation.</summary>
    ChangedSince,
}

/// <summary>
/// The outcome of a change of custom fields.
/// </summary>
/// <param name="Error">Why nothing was changed, or <see langword="null"/>.</param>
public sealed record CustomFieldResult(CustomFieldErrorCode? Error = null)
{
    /// <summary>
    /// Gets the field.
    /// </summary>
    public Id<CustomField>? FieldId { get; init; }

    /// <summary>
    /// Gets the name or choice the error is about.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Gets the limit the error is about.
    /// </summary>
    public int? Limit { get; init; }

    /// <summary>
    /// Gets the values that don't fit, for <see cref="CustomFieldErrorCode.DoesNotFit"/>.
    /// </summary>
    public CustomFieldTypeCheck? Check { get; init; }

    /// <summary>
    /// Gets the operation <see cref="UndoCustomFieldOperation.UndoCustomFieldOperationCommand"/> takes back, for a
    /// deletion and a type change.
    /// </summary>
    public Id<MetadataOperation>? OperationId { get; init; }

    /// <summary>
    /// Gets the number of items whose value changed.
    /// </summary>
    public int ChangedItems { get; init; }

    /// <summary>
    /// Gets the number of items an undo left alone, since they were changed after the operation.
    /// </summary>
    public int SkippedItems { get; init; }
}
