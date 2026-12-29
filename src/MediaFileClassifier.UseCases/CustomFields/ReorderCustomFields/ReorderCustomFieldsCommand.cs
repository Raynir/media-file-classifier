using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.CustomFields.ReorderCustomFields;

/// <summary>
/// Changes the order of the custom fields, which is also that of the editor, the filters and the Sort menu.
/// </summary>
/// <param name="FieldIds">The fields in their new order.</param>
public sealed record ReorderCustomFieldsCommand(IReadOnlyList<Id<CustomField>> FieldIds) : IRequest<CustomFieldResult>;

/// <summary>
/// Handles <see cref="ReorderCustomFieldsCommand"/>.
/// </summary>
/// <param name="changes">Runs the change.</param>
public sealed class ReorderCustomFieldsCommandHandler(CustomFieldChanges changes) : IRequestHandler<ReorderCustomFieldsCommand, CustomFieldResult>
{
    /// <inheritdoc />
    public Task<CustomFieldResult> Handle(ReorderCustomFieldsCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return changes.RunAsync(
            null,
            async (library, token) =>
            {
                await library.CustomFields.ReorderAsync(request.FieldIds, token).ConfigureAwait(false);
                return (null, new CustomFieldChangeResult(CustomFieldChangeStatus.Done, []));
            },
            cancellationToken);
    }
}
