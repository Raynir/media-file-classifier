using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// The items with a GPS latitude and longitude.
/// </summary>
internal sealed class HasLocationFilter : FilterDefinition<BooleanValue>, IYesNoFacet
{
    /// <summary>The filter ID.</summary>
    public const string FilterId = "has-location";

    /// <inheritdoc />
    public override string Id => FilterId;

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_HasLocation";

    /// <inheritdoc />
    public override int Order => 660;

    /// <inheritdoc />
    public override FilterGroup Group => FilterGroup.Places;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.Boolean;

    /// <inheritdoc />
    protected override string? ToSql(BooleanValue value, IFilterSql sql)
    {
        var has = $"({sql.TechnicalMetadata("location_latitude")} IS NOT NULL AND {sql.TechnicalMetadata("location_longitude")} IS NOT NULL)";
        return value.Value ? has : $"NOT {has}";
    }
}
