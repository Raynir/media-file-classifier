using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.CustomFields.UndoCustomFieldOperation;

/// <summary>
/// Takes back the deletion of a custom field or choice, or a type change, with the definition and the values, also after
/// a restart. A deleted field or choice whose name is taken comes back as "{name} (restored)".
/// </summary>
/// <param name="OperationId">The operation.</param>
/// <param name="Progress">Reports the values put back. Until it ends, a cancellation leaves everything as it was.</param>
public sealed record UndoCustomFieldOperationCommand(Id<MetadataOperation> OperationId, IProgress<CustomFieldProgress>? Progress = null) : IRequest<CustomFieldResult>;

/// <summary>
/// Handles <see cref="UndoCustomFieldOperationCommand"/>.
/// </summary>
/// <param name="changes">Runs the change.</param>
public sealed class UndoCustomFieldOperationCommandHandler(CustomFieldChanges changes) : IRequestHandler<UndoCustomFieldOperationCommand, CustomFieldResult>
{
    /// <inheritdoc />
    public Task<CustomFieldResult> Handle(UndoCustomFieldOperationCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return changes.RunAsync(
            null,
            async (library, token) =>
                (null, await library.CustomFields.UndoAsync(request.OperationId, CultureInfo.CurrentCulture, request.Progress, token).ConfigureAwait(false)),
            cancellationToken);
    }
}
