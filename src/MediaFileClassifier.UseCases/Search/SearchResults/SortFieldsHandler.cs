using MediaFileClassifier.UseCases.CustomFields;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.SearchResults;

/// <summary>
/// Reads the fields of the Sort menu again after custom fields changed (E07-S06).
/// </summary>
/// <param name="persistence">Keeps the fields and the orders.</param>
public sealed class SortFieldsHandler(SortStatePersistence persistence) : INotificationHandler<CustomFieldsChanged>
{
    /// <inheritdoc />
    public Task Handle(CustomFieldsChanged notification, CancellationToken cancellationToken) => persistence.LoadFieldsAsync();
}
