using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.CustomFields.DeleteCustomFieldChoice;

/// <summary>
/// Deletes a choice, and removes it from its items or gives them another one. <see cref="CustomFieldResult.OperationId"/>
/// brings it back.
/// </summary>
/// <param name="ChoiceId">The choice.</param>
/// <param name="ReplacementId">The choice its items get, or <see langword="null"/> for none.</param>
/// <param name="Progress">Reports the values changed. Until it ends, a cancellation puts everything back.</param>
public sealed record DeleteCustomFieldChoiceCommand(
    Id<CustomFieldChoice> ChoiceId,
    Id<CustomFieldChoice>? ReplacementId = null,
    IProgress<CustomFieldProgress>? Progress = null) : IRequest<CustomFieldResult>;

/// <summary>
/// Handles <see cref="DeleteCustomFieldChoiceCommand"/>.
/// </summary>
/// <param name="changes">Runs the change.</param>
public sealed class DeleteCustomFieldChoiceCommandHandler(CustomFieldChanges changes) : IRequestHandler<DeleteCustomFieldChoiceCommand, CustomFieldResult>
{
    /// <inheritdoc />
    public Task<CustomFieldResult> Handle(DeleteCustomFieldChoiceCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var operation = new MetadataOperation(MetadataOperationKind.CustomFieldChoiceDelete);
        return changes.RunAsync(
            operation.Id,
            async (library, token) =>
                (null, await library.CustomFields.DeleteChoiceAsync(request.ChoiceId, request.ReplacementId, operation, request.Progress, token).ConfigureAwait(false)),
            cancellationToken);
    }
}
