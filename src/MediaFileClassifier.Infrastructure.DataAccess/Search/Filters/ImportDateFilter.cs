using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// When the item was added to this library, in local days, with the presets of the date filter (D302).
/// </summary>
internal sealed class ImportDateFilter(TimeProvider time) : FilterDefinition<DateRangeValue>, IFilterPresets, IFilterPresetDates
{
    /// <summary>The filter ID.</summary>
    public const string FilterId = "import-date";

    private readonly DateFilter dates = new(time);

    /// <inheritdoc />
    public override string Id => FilterId;

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_ImportDate";

    /// <inheritdoc />
    public override int Order => 310;

    /// <inheritdoc />
    public override FilterGroup Group => FilterGroup.Dates;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.DateRange;

    /// <inheritdoc />
    public IReadOnlyList<FilterPreset> Presets => dates.Presets;

    /// <inheritdoc />
    public (DateTime First, DateTime Last)? DaysOf(string preset) => dates.DaysOf(preset);

    /// <inheritdoc />
    protected override string? ToSql(DateRangeValue value, IFilterSql sql)
    {
        var zone = time.LocalTimeZone;
        if (DateFilter.Resolve(value, time.GetLocalNow().DateTime) is not { } range)
        {
            return "0";
        }

        var imported = sql.MediaItem("imported_at");
        var conditions = new List<string>();
        if (range.From is { } from)
        {
            conditions.Add($"{imported} >= {sql.Parameter(DateFilter.ToInstant(from, zone).ToUnixTimeMilliseconds())}");
        }

        if (range.To is { } to)
        {
            conditions.Add($"{imported} < {sql.Parameter(DateFilter.ToInstant(to, zone).ToUnixTimeMilliseconds())}");
        }

        return string.Join(" AND ", conditions);
    }
}
