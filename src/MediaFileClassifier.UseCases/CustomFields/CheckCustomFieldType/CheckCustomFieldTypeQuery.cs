using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.CustomFields.CheckCustomFieldType;

/// <summary>
/// Finds the items whose value doesn't fit another type (D1183), before the type is changed.
/// </summary>
/// <param name="FieldId">The field.</param>
/// <param name="Type">The new type.</param>
public sealed record CheckCustomFieldTypeQuery(Id<CustomField> FieldId, CustomFieldType Type) : IRequest<CustomFieldTypeCheck>;

/// <summary>
/// Handles <see cref="CheckCustomFieldTypeQuery"/>.
/// </summary>
/// <param name="session">The library session.</param>
public sealed class CheckCustomFieldTypeQueryHandler(ILibrarySession session) : IRequestHandler<CheckCustomFieldTypeQuery, CustomFieldTypeCheck>
{
    /// <inheritdoc />
    public Task<CustomFieldTypeCheck> Handle(CheckCustomFieldTypeQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return session.Current is { } library
            ? library.CustomFields.CheckTypeAsync(request.FieldId, request.Type, CultureInfo.CurrentCulture, cancellationToken)
            : Task.FromResult(new CustomFieldTypeCheck(0, [], 0));
    }
}
