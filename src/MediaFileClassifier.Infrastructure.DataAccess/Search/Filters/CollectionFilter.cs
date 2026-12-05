using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// The collection filter (E11-S02-T05, D700): items that are in any of the picked collections (OR; there is no match-all
/// and no exclude). A value is the collection's ID; one that can't be read, or of a collection that was deleted, matches
/// nothing. Missing and offline items match, and items removed from the library never pass the search filter (D048).
/// </summary>
/// <param name="session">The open library, whose collections the filter offers.</param>
internal sealed class CollectionFilter(ILibrarySession session) : FilterDefinition<MultiSelectValue>, IFilterOptions
{
    /// <summary>
    /// The filter's ID.
    /// </summary>
    public const string FilterId = "collection";

    /// <inheritdoc />
    public override string Id => FilterId;

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_Collection";

    /// <inheritdoc />
    public override int Order => 650;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.MultiSelect;

    /// <inheritdoc />
    public bool ValuesAreEntities => true;

    /// <summary>
    /// Lists every collection with its item count, A to Z; nothing without an open library.
    /// </summary>
    /// <param name="prefix">Ignored: the panel narrows the list.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>The collections, each its own ID as the value and its name as the label.</returns>
    public async ValueTask<IReadOnlyList<FilterOption>> GetOptionsAsync(string? prefix, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library)
        {
            return [];
        }

        var collections = await library.Collections.GetAllAsync(cancellationToken).ConfigureAwait(false);
        return [.. collections
            .OrderBy(collection => collection.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(collection => new FilterOption(collection.Id.ToString(), DisplayName: collection.Name, Count: collection.ItemCount))];
    }

    /// <inheritdoc />
    protected override string? ToSql(MultiSelectValue value, IFilterSql sql)
    {
        var ids = value.Values
            .Select(text => Guid.TryParse(text, out var guid) ? guid.ToString() : null)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Select(sql.Parameter)
            .ToList();

        return ids.Count == 0
            ? "0"
            : $"""EXISTS (SELECT 1 FROM "collection_membership" c WHERE c."item_id" = {sql.ItemId} AND c."collection_id" IN ({string.Join(", ", ids)}))""";
    }
}
