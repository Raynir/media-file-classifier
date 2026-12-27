namespace MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

#pragma warning disable CA1033 // Default implementations in interfaces: a filter that needs another one implements the member.

/// <summary>
/// A filter whose values show how many items they'd find (E10-S06). A definition implements it, usually through
/// <see cref="IListFacet"/> or <see cref="IYesNoFacet"/>, and the facet counts pick it up.
/// <para>
/// The count of a value is the number of items that match every other filter, <see cref="GetFixedPart"/> and the condition
/// of <see cref="GetFacetValue"/>. It's built from the filter's own <see cref="IFilterDefinition.ToSql"/>, so it can't
/// differ from the results of picking the value.
/// </para>
/// </summary>
public interface IFacetFilter : IFilterDefinition
{
    /// <summary>
    /// Gets the values to count when the caller names none. It must be quick: a filter whose values take a while to read,
    /// or that shows only some of them, gives none and is counted only for the values the caller names.
    /// </summary>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>The values.</returns>
    ValueTask<IReadOnlyList<string>> GetFacetValuesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Makes the filter value that keeps the items with one value.
    /// </summary>
    /// <param name="value">The value to count.</param>
    /// <param name="current">The filter's value now, or <see langword="null"/> if it isn't set, for its options such as
    /// "include subfolders".</param>
    /// <returns>The filter value, never empty.</returns>
    FilterValue GetFacetValue(string value, FilterValue? current);

    /// <summary>
    /// Gets the part of the filter's value that applies to its own counts too, such as excluded tags. By default there's
    /// none: a filter's own values are counted as if it were off (D1197).
    /// </summary>
    /// <param name="current">The filter's value now.</param>
    /// <returns>The part, or <see langword="null"/> for none.</returns>
    FilterValue? GetFixedPart(FilterValue current) => null;
}

/// <summary>
/// A facet filter with a list of values to pick from (<see cref="MultiSelectValue"/>).
/// </summary>
public interface IListFacet : IFacetFilter, IFilterOptions
{
    /// <inheritdoc />
    async ValueTask<IReadOnlyList<string>> IFacetFilter.GetFacetValuesAsync(CancellationToken cancellationToken) =>
        [.. (await GetOptionsAsync(null, cancellationToken).ConfigureAwait(false)).Select(option => option.Value)];

    /// <inheritdoc />
    FilterValue IFacetFilter.GetFacetValue(string value, FilterValue? current) => new MultiSelectValue([value]);
}

/// <summary>
/// A facet filter that shows Any, Yes and No (<see cref="BooleanValue"/>). Its values are <see cref="Yes"/> and <see cref="No"/>.
/// </summary>
public interface IYesNoFacet : IFacetFilter
{
    /// <summary>
    /// The value of Yes.
    /// </summary>
    const string Yes = "true";

    /// <summary>
    /// The value of No.
    /// </summary>
    const string No = "false";

    /// <inheritdoc />
    ValueTask<IReadOnlyList<string>> IFacetFilter.GetFacetValuesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<string>>([Yes, No]);

    /// <inheritdoc />
    FilterValue IFacetFilter.GetFacetValue(string value, FilterValue? current) => new BooleanValue(string.Equals(value, Yes, StringComparison.Ordinal));
}

/// <summary>
/// A facet filter with many values that each match few items, such as tags: reading the items of each value is faster than
/// testing every item for every value.
/// </summary>
public interface IItemsFacet : IFacetFilter
{
    /// <summary>
    /// Builds the query of the items that have each value. It must find the same items as the condition of
    /// <see cref="IFacetFilter.GetFacetValue"/>.
    /// </summary>
    /// <param name="values">The values to count.</param>
    /// <param name="sql">The SQL builder; the query can't use the columns of the item.</param>
    /// <returns>A <c>SELECT</c> of two columns, an item's ID and the index of a value in <paramref name="values"/>. Rows
    /// may repeat.</returns>
    string ToItemsSql(IReadOnlyList<string> values, IFilterSql sql);
}
