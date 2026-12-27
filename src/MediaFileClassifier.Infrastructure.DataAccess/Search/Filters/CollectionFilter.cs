using System.Globalization;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// The collection filter (E11-S02-T05, D700): items that are in any of the picked collections (OR; there is no match-all
/// and no exclude). A value is the collection's ID, with a plus after it to take its sub-collections too (E11-S04); one that can't be read, or of a collection that was deleted, matches
/// nothing. Missing and offline items match, and items removed from the library never pass the search filter (D048).
/// </summary>
/// <param name="session">The open library, whose collections the filter offers.</param>
internal sealed class CollectionFilter(ILibrarySession session) : FilterDefinition<MultiSelectValue>, IListFacet, IItemsFacet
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
    public override FilterGroup Group => FilterGroup.Places;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.MultiSelect;

    /// <inheritdoc />
    public bool ValuesAreEntities => true;

    /// <summary>
    /// Lists every collection with its own item count as a tree, siblings A to Z; nothing without an open library.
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

        // A tree (E11-S04): siblings A to Z, each parent's children right after it, with the collection's own count.
        var byParent = collections.ToLookup(collection => collection.ParentId);
        var ids = collections.Select(collection => collection.Id).ToHashSet();
        var options = new List<FilterOption>(collections.Count);
        var seen = new HashSet<Id<Collection>>();
        void Add(Id<Collection>? parent, int depth)
        {
            foreach (var collection in byParent[parent].OrderBy(collection => collection.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (!seen.Add(collection.Id))
                {
                    continue;
                }

                options.Add(new FilterOption(collection.Id.ToString(), DisplayName: collection.Name, Count: collection.ItemCount, Depth: depth, HasChildren: byParent[collection.Id].Any()));
                Add(collection.Id, depth + 1);
            }
        }

        Add(null, 0);

        // A collection whose parent is missing (a damaged library) still shows, at the top.
        foreach (var orphan in collections.Where(collection => collection.ParentId is { } parent && !ids.Contains(parent)))
        {
            Add(orphan.ParentId, 0);
        }

        return options;
    }

    /// <summary>
    /// Gives no values: the caller names the collections it shows, with or without their sub-collections. Reading the
    /// list again would also count every collection's items.
    /// </summary>
    /// <param name="cancellationToken">Cancels nothing.</param>
    /// <returns>No values.</returns>
    ValueTask<IReadOnlyList<string>> IFacetFilter.GetFacetValuesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<string>>([]);

    /// <inheritdoc />
    public string ToItemsSql(IReadOnlyList<string> values, IFilterSql sql)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(sql);

        // Every value's collection, with its descendants when the value includes them, as the condition below has them.
        var roots = values
            .Select((text, index) => (Text: text, Index: index))
            .Where(value => Guid.TryParse(SubOptionValue.Of(value.Text), out _))
            .Select(value => $"SELECT {sql.Parameter(Guid.Parse(SubOptionValue.Of(value.Text)).ToString())}, {value.Index.ToString(CultureInfo.InvariantCulture)}, {(SubOptionValue.Includes(value.Text) ? 1 : 0)}")
            .ToList();
        return roots.Count == 0
            ? "SELECT NULL, 0 WHERE 0"
            : $"""
              WITH RECURSIVE "subtree"("id", "value", "deep") AS (
                  SELECT * FROM ({string.Join(" UNION ALL ", roots)})
                  UNION
                  SELECT k."id", s."value", 1 FROM "subtree" s JOIN "collection" k ON k."parent_id" = s."id" WHERE s."deep" = 1)
              SELECT c."item_id", s."value" FROM "subtree" s JOIN "collection_membership" c ON c."collection_id" = s."id"
              """;
    }

    /// <inheritdoc />
    protected override string? ToSql(MultiSelectValue value, IFilterSql sql)
    {
        // A value is a collection's ID, or the ID and a plus for the collection with all its sub-collections (E11-S04).
        var own = new List<string>();
        var withSubs = new List<string>();
        foreach (var text in value.Values)
        {
            if (!Guid.TryParse(SubOptionValue.Of(text), out var guid))
            {
                continue;
            }

            (SubOptionValue.Includes(text) ? withSubs : own).Add(guid.ToString());
        }

        var conditions = new List<string>();
        var ownIds = own.Distinct(StringComparer.Ordinal).Select(sql.Parameter).ToList();
        if (ownIds.Count > 0)
        {
            conditions.Add($"""c."collection_id" IN ({string.Join(", ", ownIds)})""");
        }

        var roots = withSubs.Distinct(StringComparer.Ordinal).Select(id => $"SELECT {sql.Parameter(id)}").ToList();
        if (roots.Count > 0)
        {
            // The recursive CTE collects each root and its descendants; UNION ends even on a loop in a damaged database.
            conditions.Add(
                $"""
                c."collection_id" IN (
                    WITH RECURSIVE "subtree"("id") AS (
                        {string.Join(" UNION ", roots)}
                        UNION
                        SELECT k."id" FROM "collection" k JOIN "subtree" s ON k."parent_id" = s."id")
                    SELECT "id" FROM "subtree")
                """);
        }

        return conditions.Count == 0
            ? "0"
            : $"""EXISTS (SELECT 1 FROM "collection_membership" c WHERE c."item_id" = {sql.ItemId} AND ({string.Join(" OR ", conditions)}))""";
    }
}
