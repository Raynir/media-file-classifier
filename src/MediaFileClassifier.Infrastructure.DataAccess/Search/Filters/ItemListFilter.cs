using System.Text.Json;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// Narrows to a temporary list of items. It has no control in the Filters flyout, only its chip.
/// </summary>
internal sealed class ItemListFilter : FilterDefinition<ItemListValue>
{
    public override string Id => ItemListValue.FilterId;

    public override string DisplayNameKey => "Filter_ItemList";

    public override int Order => 1000;

    public override FilterValueKind Kind => FilterValueKind.ItemList;

    // One parameter for any number of items: SQLite takes only so many in a statement.
    protected override string? ToSql(ItemListValue value, IFilterSql sql) =>
        $"{sql.ItemId} IN (SELECT value FROM json_each({sql.Parameter(JsonSerializer.Serialize(value.Ids.Select(id => id.Value.ToString())))}))";
}
