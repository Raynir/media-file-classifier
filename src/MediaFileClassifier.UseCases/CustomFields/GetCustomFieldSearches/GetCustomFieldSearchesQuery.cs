using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.UseCases.Search.Filters;
using MediatR;

namespace MediaFileClassifier.UseCases.CustomFields.GetCustomFieldSearches;

/// <summary>
/// Finds the saved searches that filter by a custom field, which the question before deleting it names.
/// </summary>
/// <param name="FieldId">The field.</param>
public sealed record GetCustomFieldSearchesQuery(Id<CustomField> FieldId) : IRequest<IReadOnlyList<string>>;

/// <summary>
/// Handles <see cref="GetCustomFieldSearchesQuery"/>.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="customFields">The filters of custom fields.</param>
/// <param name="serializer">Reads the stored filters.</param>
public sealed class GetCustomFieldSearchesQueryHandler(ILibrarySession session, CustomFieldFilters customFields, FilterStateSerializer serializer)
    : IRequestHandler<GetCustomFieldSearchesQuery, IReadOnlyList<string>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> Handle(GetCustomFieldSearchesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return [];
        }

        // A filter left from another type of the field, or by a deleted choice, isn't read: deleting the field changes nothing for it.
        await customFields.EnsureLoadedAsync().ConfigureAwait(false);
        return
        [
            .. (await library.SavedSearches.GetAllAsync(cancellationToken).ConfigureAwait(false))
                .Where(search => serializer.Deserialize(search.Query.FiltersJson).Values.Keys
                    .Any(id => CustomFieldFilterId.TryParse(id, out var fieldId, out _) && fieldId == request.FieldId))
                .Select(search => search.Name)
                .Order(StringComparer.CurrentCultureIgnoreCase),
        ];
    }
}
