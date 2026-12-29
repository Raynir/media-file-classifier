using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// The size of the file shown, in bytes (D1191). A RAW + JPEG pair counts the picture's file.
/// </summary>
internal sealed class FileSizeFilter : FilterDefinition<RangeValue>, IFilterRangeInfo, IFilterPresets
{
    /// <summary>The filter ID.</summary>
    public const string FilterId = "file-size";

    /// <inheritdoc />
    public override string Id => FilterId;

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_FileSize";

    /// <inheritdoc />
    public override int Order => 460;

    /// <inheritdoc />
    public override FilterGroup Group => FilterGroup.Media;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.Range;

    private const double Mb = 1024 * 1024;

    /// <inheritdoc />
    public string? UnitKey => "Filter_Unit_Mb";

    /// <inheritdoc />
    public double? Minimum => 0;

    /// <inheritdoc />
    public double? Maximum => null;

    /// <inheritdoc />
    public RangeFormat Format => RangeFormat.FileSize;

    /// <inheritdoc />
    public IReadOnlyList<FilterPreset> Presets { get; } =
    [
        new("under-1-mb", "Filter_FileSize_Under1Mb", null, Mb),
        new("1-10-mb", "Filter_FileSize_To10Mb", Mb, 10 * Mb),
        new("10-100-mb", "Filter_FileSize_To100Mb", 10 * Mb, 100 * Mb),
        new("100-mb-1-gb", "Filter_FileSize_To1Gb", 100 * Mb, 1024 * Mb),
        new("over-1-gb", "Filter_FileSize_Over1Gb", 1024 * Mb, null),
    ];

    /// <inheritdoc />
    protected override string? ToSql(RangeValue value, IFilterSql sql)
    {
        var column = sql.MediaItem("size_bytes");
        var conditions = new List<string> { $"{column} IS NOT NULL" };
        if (value.Min is { } min)
        {
            conditions.Add($"{column} >= {sql.Parameter(min)}");
        }

        if (value.Max is { } max)
        {
            conditions.Add($"{column} <= {sql.Parameter(max)}");
        }

        return string.Join(" AND ", conditions);
    }
}
