using System.Globalization;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.CustomFields.UpdateCustomField;

/// <summary>
/// Stores a custom field as the dialog shows it: name, unit, choices and type. A new type converts the values and is
/// refused if some don't fit (D1183). Choices are deleted with
/// <see cref="DeleteCustomFieldChoice.DeleteCustomFieldChoiceCommand"/>, not by leaving them out.
/// </summary>
/// <param name="Field">The field as it should be.</param>
/// <param name="Progress">Reports the values converted. Until it ends, a cancellation puts everything back.</param>
public sealed record UpdateCustomFieldCommand(CustomFieldUpdate Field, IProgress<CustomFieldProgress>? Progress = null) : IRequest<CustomFieldResult>;

/// <summary>
/// Handles <see cref="UpdateCustomFieldCommand"/>.
/// </summary>
/// <param name="changes">Runs the change.</param>
public sealed class UpdateCustomFieldCommandHandler(CustomFieldChanges changes) : IRequestHandler<UpdateCustomFieldCommand, CustomFieldResult>
{
    /// <inheritdoc />
    public async Task<CustomFieldResult> Handle(UpdateCustomFieldCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var operation = new MetadataOperation(MetadataOperationKind.CustomFieldChange);
        var converts = false;
        var hadChoices = false;
        var result = await changes.RunAsync(
            operation.Id,
            async (library, token) =>
            {
                var existing = await library.CustomFields.GetAllAsync(cancellationToken: token).ConfigureAwait(false);
                if (existing.FirstOrDefault(field => field.Field.Id == request.Field.FieldId) is not { } current)
                {
                    return (new CustomFieldResult(CustomFieldErrorCode.NotFound), null);
                }

                converts = current.Field.Type != request.Field.Type;
                hadChoices = current.Choices.Count > 0;
                var update = request.Field with
                {
                    Name = request.Field.Name.Trim(),
                    Unit = string.IsNullOrWhiteSpace(request.Field.Unit) ? null : request.Field.Unit.Trim(),
                    Choices = [.. request.Field.Choices.Select(choice => choice with { Name = choice.Name.Trim() })],
                };
                var error = CustomFieldValidator.CheckField(update.Name, update.Unit, update.FieldId, existing);
                if (error is null && update.Type == CustomFieldType.Choice)
                {
                    // Choices that aren't named stay, so they count too.
                    var kept = current.Choices.Where(choice => update.Choices.All(other => other.Id != choice.Id)).Select(choice => choice.Name);
                    error = CustomFieldValidator.CheckChoices([.. update.Choices.Select(choice => choice.Name), .. kept], current.Choices.Count);
                }

                return error is not null
                    ? (error, null)
                    : (null, await library.CustomFields.UpdateAsync(update, operation, CultureInfo.CurrentCulture, request.Progress, token).ConfigureAwait(false));
            },
            cancellationToken,
            keepsValues: () => !converts).ConfigureAwait(false);

        // Without a new type, or without values and choices, there is nothing in the history to undo.
        return converts && (result.ChangedItems > 0 || hadChoices) ? result : result with { OperationId = null };
    }
}
