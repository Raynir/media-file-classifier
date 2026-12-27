using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.CustomFields;
using MediatR;

namespace MediaFileClassifier.UseCases.Metadata.EditMetadata;

/// <summary>
/// Checks the edits of custom fields against the library's fields, and adds the new choices they name.
/// </summary>
internal static class CustomFieldEdits
{
    /// <summary>
    /// Checks the edits.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="edits">All the edits.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The first problem, or <see langword="null"/>.</returns>
    public static async Task<MetadataValidationError?> CheckAsync(IOpenLibrary library, IReadOnlyList<MetadataEdit> edits, CancellationToken cancellationToken)
    {
        if (edits.All(edit => edit.ChangedCustomField is null))
        {
            return null;
        }

        var fields = (await library.CustomFields.GetAllAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).ToDictionary(field => field.Field.Id);
        foreach (var edit in edits.Where(edit => edit.ChangedCustomField is not null))
        {
            var id = edit.ChangedCustomField!.Value;
            if (!fields.TryGetValue(id, out var field))
            {
                return Error(MetadataValidationCode.CustomFieldMissing, id);
            }

            var error = edit switch
            {
                MetadataEdit.SetCustomField { Value: { } value } => Check(field, value),
                MetadataEdit.SetCustomChoice choice => Check(field, choice.Name.Trim()),
                _ => null,
            };
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    /// <summary>
    /// Replaces the choices named by text with their IDs, and adds those the field doesn't have.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="edits">The checked edits.</param>
    /// <param name="publisher">Announces new choices.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The edits to apply.</returns>
    public static async Task<IReadOnlyList<MetadataEdit>> ResolveChoicesAsync(
        IOpenLibrary library,
        IReadOnlyList<MetadataEdit> edits,
        IPublisher publisher,
        CancellationToken cancellationToken)
    {
        if (!edits.OfType<MetadataEdit.SetCustomChoice>().Any())
        {
            return edits;
        }

        var known = (await library.CustomFields.GetAllAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            .SelectMany(field => field.Choices).Select(choice => choice.Id).ToHashSet();
        List<MetadataEdit> resolved = [];
        var added = false;
        foreach (var edit in edits)
        {
            if (edit is not MetadataEdit.SetCustomChoice named)
            {
                resolved.Add(edit);
                continue;
            }

            // The field can have been deleted since the check; the edit then does nothing.
            if (await library.CustomFields.AddChoiceAsync(named.FieldId, named.Name.Trim(), cancellationToken).ConfigureAwait(false) is { } choice)
            {
                added |= known.Add(choice.Id);
                resolved.Add(new MetadataEdit.SetCustomField(named.FieldId, CustomFieldValue.FromChoice(choice.Id, choice.Name)));
            }
        }

        if (added)
        {
            await publisher.Publish(new CustomFieldsChanged(), CancellationToken.None).ConfigureAwait(false);
        }

        return resolved;
    }

    private static MetadataValidationError? Check(Infrastructure.Abstractions.Repositories.CustomFieldDefinition field, CustomFieldValue value) => value switch
    {
        _ when value.Type != field.Field.Type => Error(MetadataValidationCode.WrongValueKind, field.Field.Id),
        { Text.Length: > CustomFieldLimits.TextLength } => Error(MetadataValidationCode.TextTooLong, field.Field.Id, CustomFieldLimits.TextLength),
        { ChoiceId: { } choice } when field.Choices.All(other => other.Id != choice) => Error(MetadataValidationCode.CustomFieldMissing, field.Field.Id),
        _ => null,
    };

    private static MetadataValidationError? Check(Infrastructure.Abstractions.Repositories.CustomFieldDefinition field, string choice)
    {
        if (field.Field.Type != CustomFieldType.Choice)
        {
            return Error(MetadataValidationCode.WrongValueKind, field.Field.Id);
        }

        if (!CustomFieldFormat.IsChoiceName(choice))
        {
            return Error(MetadataValidationCode.ChoiceInvalid, field.Field.Id, CustomFieldLimits.ChoiceLength);
        }

        return field.Choices.Count >= CustomFieldLimits.Choices && field.Choices.All(other => other.NameKey != CustomField.KeyOf(choice))
            ? Error(MetadataValidationCode.TooManyChoices, field.Field.Id, CustomFieldLimits.Choices)
            : null;
    }

    private static MetadataValidationError Error(MetadataValidationCode code, Id<CustomField> fieldId, int? limit = null) =>
        new(code, Limit: limit) { CustomField = fieldId };
}
