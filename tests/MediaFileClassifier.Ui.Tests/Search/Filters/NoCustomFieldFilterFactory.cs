using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Ui.Tests.Search.Filters;

/// <summary>
/// The filter factory of a test app without custom fields.
/// </summary>
internal sealed class NoCustomFieldFilterFactory : ICustomFieldFilterFactory
{
    /// <inheritdoc />
    public ICustomFieldFilter Create(CustomFieldDefinition definition, int index) => throw new NotSupportedException("This test has no custom fields.");
}
