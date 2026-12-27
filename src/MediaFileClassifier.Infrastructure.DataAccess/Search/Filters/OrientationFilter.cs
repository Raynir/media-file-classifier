using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// The shape of the picture as shown, after its EXIF rotation; several shapes are alternatives (D1195).
/// </summary>
internal sealed class OrientationFilter : FilterDefinition<MultiSelectValue>, IFilterOptions
{
    /// <summary>The filter ID.</summary>
    public const string FilterId = "orientation";

    /// <inheritdoc />
    public override string Id => FilterId;

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_Orientation";

    /// <inheritdoc />
    public override int Order => 350;

    /// <inheritdoc />
    public override FilterGroup Group => FilterGroup.Media;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.MultiSelect;

    /// <summary>The picture is wider than it is high.</summary>
    public const string Landscape = "Landscape";

    /// <summary>The picture is higher than it is wide.</summary>
    public const string Portrait = "Portrait";

    /// <summary>The sides differ by at most 2 % of the longer one (D1195).</summary>
    public const string Square = "Square";

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<FilterOption>> GetOptionsAsync(string? prefix, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<FilterOption>>(
            [.. new[] { Landscape, Portrait, Square }.Select(name => new FilterOption(name, "Filter_Orientation_" + name))]);

    /// <inheritdoc />
    protected override string? ToSql(MultiSelectValue value, IFilterSql sql)
    {
        var width = sql.TechnicalMetadata("width");
        var height = sql.TechnicalMetadata("height");

        // Orientations from Transpose (5) on swap the axes (EXIF orientation; D106 for videos).
        var swaps = $"{sql.TechnicalMetadata("orientation")} >= 5";
        var shownWidth = $"(CASE WHEN {swaps} THEN {height} ELSE {width} END)";
        var shownHeight = $"(CASE WHEN {swaps} THEN {width} ELSE {height} END)";
        var square = $"abs({width} - {height}) * 50 <= max({width}, {height})";
        var conditions = value.Values
            .Select(shape => shape switch
            {
                Landscape => $"({shownWidth} > {shownHeight} AND NOT {square})",
                Portrait => $"({shownHeight} > {shownWidth} AND NOT {square})",
                Square => $"({square})",
                _ => null,
            })
            .OfType<string>()
            .ToList();
        return conditions.Count == 0 ? "0" : $"{width} > 0 AND {height} > 0 AND ({string.Join(" OR ", conditions)})";
    }
}
