using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.CustomFields.DeleteCustomField;

/// <summary>
/// Deletes a custom field with its values (D1184). <see cref="CustomFieldResult.OperationId"/> brings it back.
/// </summary>
/// <param name="FieldId">The field.</param>
/// <param name="Progress">Reports the values removed. Until it ends, a cancellation puts everything back.</param>
public sealed record DeleteCustomFieldCommand(Id<CustomField> FieldId, IProgress<CustomFieldProgress>? Progress = null) : IRequest<CustomFieldResult>;

/// <summary>
/// Handles <see cref="DeleteCustomFieldCommand"/>.
/// </summary>
/// <param name="changes">Runs the change.</param>
public sealed class DeleteCustomFieldCommandHandler(CustomFieldChanges changes) : IRequestHandler<DeleteCustomFieldCommand, CustomFieldResult>
{
    /// <inheritdoc />
    public Task<CustomFieldResult> Handle(DeleteCustomFieldCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var operation = new MetadataOperation(MetadataOperationKind.CustomFieldDelete);
        return changes.RunAsync(
            operation.Id,
            async (library, token) => (null, await library.CustomFields.DeleteAsync(request.FieldId, operation, request.Progress, token).ConfigureAwait(false)),
            cancellationToken);
    }
}
