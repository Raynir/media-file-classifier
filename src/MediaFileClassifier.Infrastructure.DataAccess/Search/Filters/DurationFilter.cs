using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// The length of videos and animated images, in seconds (D1191). Items without a length are left out.
/// </summary>
internal sealed class DurationFilter : FilterDefinition<RangeValue>, IFilterRangeInfo, IFilterPresets
{
    /// <summary>The filter ID.</summary>
    public const string FilterId = "duration";

    /// <inheritdoc />
    public override string Id => FilterId;

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_Duration";

    /// <inheritdoc />
    public override int Order => 450;

    /// <inheritdoc />
    public override FilterGroup Group => FilterGroup.Media;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.Range;

    /// <inheritdoc />
    public string? UnitKey => "Filter_Unit_Min";

    /// <inheritdoc />
    public double? Minimum => 0;

    /// <inheritdoc />
    public double? Maximum => null;

    /// <inheritdoc />
    public RangeFormat Format => RangeFormat.Duration;

    /// <inheritdoc />
    public IReadOnlyList<FilterPreset> Presets { get; } =
    [
        new("under-10-s", "Filter_Duration_Under10Seconds", null, 10),
        new("10-s-1-min", "Filter_Duration_To1Minute", 10, 60),
        new("1-5-min", "Filter_Duration_To5Minutes", 60, 300),
        new("5-30-min", "Filter_Duration_To30Minutes", 300, 1800),
        new("over-30-min", "Filter_Duration_Over30Minutes", 1800, null),
    ];

    /// <inheritdoc />
    protected override string? ToSql(RangeValue value, IFilterSql sql)
    {
        var column = sql.TechnicalMetadata("duration");
        var conditions = new List<string> { $"{column} IS NOT NULL" };
        if (value.Min is { } min)
        {
            conditions.Add($"{column} >= {sql.Parameter(min * 1000)}");
        }

        if (value.Max is { } max)
        {
            conditions.Add($"{column} <= {sql.Parameter(max * 1000)}");
        }

        return string.Join(" AND ", conditions);
    }
}
