using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.UseCases.Collections;

/// <summary>
/// The name order of collection lists: by name in the current culture, ignoring case, then by creation so equal names
/// keep a stable order.
/// </summary>
internal static class CollectionNames
{
    /// <summary>
    /// Gets the name comparer.
    /// </summary>
    public static StringComparer Comparer => StringComparer.CurrentCultureIgnoreCase;

    /// <summary>
    /// Sorts collections by name.
    /// </summary>
    /// <param name="collections">The collections.</param>
    /// <returns>The collections in name order.</returns>
    public static IOrderedEnumerable<CollectionSummary> Sort(IEnumerable<CollectionSummary> collections) =>
        collections.OrderBy(collection => collection.Name, Comparer).ThenBy(collection => collection.CreatedAt);
}
