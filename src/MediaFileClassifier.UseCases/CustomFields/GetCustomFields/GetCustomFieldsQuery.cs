using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.CustomFields.GetCustomFields;

/// <summary>
/// Reads the custom fields of the open library in their order.
/// </summary>
/// <param name="IncludeUsage">Whether to count the items with a value and list the deleted fields, as the dialog shows them.</param>
/// <param name="IncludeDeleted">Whether <see cref="CustomFieldsView.Fields"/> has deleted fields and choices too, for the names in the edit history.</param>
public sealed record GetCustomFieldsQuery(bool IncludeUsage = false, bool IncludeDeleted = false) : IRequest<CustomFieldsView>;

/// <summary>
/// The custom fields of a library.
/// </summary>
/// <param name="Fields">The fields in order.</param>
/// <param name="Usage">The items with a value.</param>
/// <param name="Deleted">The deleted fields that can be brought back, the last deleted first.</param>
public sealed record CustomFieldsView(IReadOnlyList<CustomFieldDefinition> Fields, CustomFieldUsage Usage, IReadOnlyList<DeletedCustomField> Deleted);

/// <summary>
/// Handles <see cref="GetCustomFieldsQuery"/>.
/// </summary>
/// <param name="session">The library session.</param>
public sealed class GetCustomFieldsQueryHandler(ILibrarySession session) : IRequestHandler<GetCustomFieldsQuery, CustomFieldsView>
{
    /// <inheritdoc />
    public async Task<CustomFieldsView> Handle(GetCustomFieldsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var none = new CustomFieldsView([], new CustomFieldUsage(new Dictionary<Domain.Identity.Id<Domain.Metadata.CustomFields.CustomField>, int>(), new Dictionary<Domain.Identity.Id<Domain.Metadata.CustomFields.CustomFieldChoice>, int>()), []);
        if (session.Current is not { } library)
        {
            return none;
        }

        var fields = none with { Fields = await library.CustomFields.GetAllAsync(request.IncludeDeleted, cancellationToken).ConfigureAwait(false) };
        return !request.IncludeUsage
            ? fields
            : fields with
            {
                Usage = await library.CustomFields.GetUsageAsync(cancellationToken).ConfigureAwait(false),
                Deleted = await library.CustomFields.GetDeletedAsync(cancellationToken).ConfigureAwait(false),
            };
    }
}
