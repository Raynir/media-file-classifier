using System.Globalization;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Database;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// Makes the filters of custom fields (E07-S06): one kind per type of field.
/// </summary>
/// <param name="time">The clock and the local time zone, for the presets of dates.</param>
internal sealed class CustomFieldFilterFactory(TimeProvider time) : ICustomFieldFilterFactory
{
    // After every other filter, so their chips come last too.
    private const int FirstOrder = 2000;

    /// <inheritdoc />
    public ICustomFieldFilter Create(CustomFieldDefinition definition, int index)
    {
        ArgumentNullException.ThrowIfNull(definition);

        var order = FirstOrder + index;
        return definition.Field.Type switch
        {
            CustomFieldType.Text => new CustomTextFilter(definition, order),
            CustomFieldType.Number => new CustomNumberFilter(definition, order),
            CustomFieldType.Date => new CustomDateFilter(definition, order, time),
            CustomFieldType.Choice => new CustomChoiceFilter(definition, order),
            CustomFieldType.Rating => new CustomRatingFilter(definition, order),
            _ => throw new ArgumentOutOfRangeException(nameof(definition), definition.Field.Type, "A type without a filter."),
        };
    }
}

/// <summary>
/// What the filters of all custom fields share. An item matches by its value, or by having none when the filter takes
/// those too. The values of a deleted field or choice are gone from the table, so nothing checks for them here.
/// </summary>
/// <typeparam name="TValue">The value type.</typeparam>
/// <param name="definition">The field.</param>
/// <param name="order">The filter's order.</param>
internal abstract class CustomFieldFilter<TValue>(CustomFieldDefinition definition, int order) : FilterDefinition<TValue>, ICustomFieldFilter, IFacetFilter
    where TValue : FilterValue
{
    /// <inheritdoc />
    public CustomFieldDefinition Field => definition;

    /// <inheritdoc />
    public override string Id { get; } = CustomFieldFilterId.Of(definition.Field.Id, definition.Field.Type);

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_Group_Custom";

    /// <inheritdoc />
    public string? DisplayName => definition.Field.Name;

    /// <inheritdoc />
    public override int Order => order;

    /// <inheritdoc />
    public override FilterGroup Group => FilterGroup.Custom;

    /// <inheritdoc />
    public virtual FilterValue? Prune(FilterValue value) => value is TValue ? value : null;

    /// <inheritdoc />
    public virtual ValueTask<IReadOnlyList<string>> GetFacetValuesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<string>>([ICustomFieldFilter.NoValue]);

    /// <inheritdoc />
    public abstract FilterValue GetFacetValue(string value, FilterValue? current);

    /// <summary>
    /// Builds the query of the items with a value that meets a condition.
    /// </summary>
    /// <param name="sql">The SQL builder.</param>
    /// <param name="condition">The condition on <c>v</c>, the row of the value, or <see langword="null"/> for any value.</param>
    /// <returns>The <c>SELECT</c>.</returns>
    protected string Items(IFilterSql sql, string? condition) =>
        $"""SELECT v."item_id" FROM "custom_value" v WHERE v."field_id" = {sql.Parameter(definition.Field.Id.Value.ToString())}{(condition is null ? string.Empty : $" AND {condition}")}""";

    /// <summary>
    /// Builds the left side of an <c>IN</c>. The plus keeps SQLite from starting with the matching items and sorting them
    /// all, which takes twice as long when half the library matches: it reads the page in order and tests each item.
    /// </summary>
    /// <param name="sql">The SQL builder.</param>
    /// <returns>The item's ID.</returns>
    protected static string Item(IFilterSql sql) => "+" + sql.ItemId;

    /// <summary>
    /// Gets the column of the number, day or stars in a condition. With several filters the plus keeps SQLite from reading
    /// the range from the index for every item: the item's own row is found by its key.
    /// </summary>
    /// <param name="sql">The SQL builder.</param>
    /// <returns>The column.</returns>
    protected static string Number(IFilterSql sql) => sql.HasSeveralCustomFields ? "+v.\"number\"" : "v.\"number\"";

    /// <summary>
    /// Builds a test of the item's own value. Several filters are faster this way, as the first one that fails ends it;
    /// a single one that matches few items is faster as a set (MFC-521).
    /// </summary>
    /// <param name="sql">The SQL builder.</param>
    /// <param name="condition">The condition on <c>v</c>, the row of the value, or <see langword="null"/> for any value.</param>
    /// <returns>The test.</returns>
    protected string HasValue(IFilterSql sql, string? condition) => $"EXISTS ({Items(sql, condition)} AND v.\"item_id\" = {sql.ItemId})";

    /// <summary>
    /// Builds the filter's condition.
    /// </summary>
    /// <param name="sql">The SQL builder.</param>
    /// <param name="condition">The condition on <c>v</c>, the row of the value, or <see langword="null"/> when no value matches.</param>
    /// <param name="orNone">Whether items without a value match.</param>
    /// <returns>The condition.</returns>
    protected string Matches(IFilterSql sql, string? condition, bool orNone)
    {
        var parts = new List<string>(2);
        if (condition is not null)
        {
            parts.Add(sql.HasSeveralCustomFields ? HasValue(sql, condition) : $"{Item(sql)} IN ({Items(sql, condition)})");
        }

        if (orNone)
        {
            parts.Add(sql.HasSeveralCustomFields ? "NOT " + HasValue(sql, null) : $"{Item(sql)} NOT IN ({Items(sql, null)})");
        }

        return parts.Count == 0 ? "0" : string.Join(" OR ", parts);
    }
}

/// <summary>
/// The filter of a text field: its text contains what was typed, ignoring case in every alphabet.
/// </summary>
/// <param name="definition">The field.</param>
/// <param name="order">The filter's order.</param>
internal sealed class CustomTextFilter(CustomFieldDefinition definition, int order) : CustomFieldFilter<TextValue>(definition, order)
{
    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.Text;

    /// <inheritdoc />
    public override FilterValue GetFacetValue(string value, FilterValue? current) => new TextValue(null) { OrNone = true };

    /// <inheritdoc />
    protected override string? ToSql(TextValue value, IFilterSql sql) => Matches(
        sql,
        value.Text.Length == 0 ? null : sql.Like($"{LibraryConnectionFactory.FoldCase}(v.\"text\")", $"%{sql.EscapeLike(LibraryDbContext.FoldCase(value.Text))}%"),
        value.OrNone);
}

/// <summary>
/// The filter of a number field: a range, both ends included.
/// </summary>
/// <param name="definition">The field.</param>
/// <param name="order">The filter's order.</param>
internal sealed class CustomNumberFilter(CustomFieldDefinition definition, int order) : CustomFieldFilter<RangeValue>(definition, order), IFilterRangeInfo
{
    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.Range;

    /// <inheritdoc />
    public string? UnitKey => null;

    /// <inheritdoc />
    public string? Unit => Field.Field.Unit;

    /// <inheritdoc />
    public double? Minimum => null;

    /// <inheritdoc />
    public double? Maximum => null;

    /// <inheritdoc />
    public RangeFormat Format => RangeFormat.Exact;

    /// <inheritdoc />
    public override FilterValue GetFacetValue(string value, FilterValue? current) => new RangeValue(null, null) { OrNone = true };

    /// <inheritdoc />
    protected override string? ToSql(RangeValue value, IFilterSql sql)
    {
        var conditions = new List<string>(2);
        if (value.Min is { } min)
        {
            conditions.Add($"{Number(sql)} >= {sql.Parameter(min)}");
        }

        if (value.Max is { } max)
        {
            conditions.Add($"{Number(sql)} <= {sql.Parameter(max)}");
        }

        return Matches(sql, conditions.Count == 0 ? null : string.Join(" AND ", conditions), value.OrNone);
    }
}

/// <summary>
/// The filter of a date field: the presets of the Date filter, resolved when the search runs, or a range of days.
/// </summary>
/// <param name="definition">The field.</param>
/// <param name="order">The filter's order.</param>
/// <param name="time">The clock and the local time zone.</param>
internal sealed class CustomDateFilter(CustomFieldDefinition definition, int order, TimeProvider time)
    : CustomFieldFilter<DateRangeValue>(definition, order), IFilterPresets, IFilterPresetDates
{
    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.DateRange;

    /// <inheritdoc />
    public IReadOnlyList<FilterPreset> Presets => DateFilter.PresetList;

    /// <inheritdoc />
    public (DateTime First, DateTime Last)? DaysOf(string preset) => DateFilter.DaysOf(preset, time);

    /// <inheritdoc />
    public override FilterValue GetFacetValue(string value, FilterValue? current) => new DateRangeValue(null, null, null) { OrNone = true };

    /// <inheritdoc />
    protected override string? ToSql(DateRangeValue value, IFilterSql sql)
    {
        if (!value.HasRange || DateFilter.Resolve(value, time.GetLocalNow().DateTime) is not { } range)
        {
            return Matches(sql, null, value.OrNone);
        }

        // Days without a time: the end is the start of the day after the last one.
        var conditions = new List<string>(2);
        if (range.From is { } from)
        {
            conditions.Add($"{Number(sql)} >= {sql.Parameter(DateOnly.FromDateTime(from).DayNumber)}");
        }

        if (range.To is { } to)
        {
            conditions.Add($"{Number(sql)} < {sql.Parameter(DateOnly.FromDateTime(to).DayNumber)}");
        }

        return Matches(sql, string.Join(" AND ", conditions), value.OrNone);
    }
}

/// <summary>
/// The filter of a choice field: any of the picked choices. A value is a choice's ID, so renaming one changes nothing.
/// </summary>
/// <param name="definition">The field.</param>
/// <param name="order">The filter's order.</param>
internal sealed class CustomChoiceFilter(CustomFieldDefinition definition, int order) : CustomFieldFilter<MultiSelectValue>(definition, order), IListFacet, IItemsFacet
{
    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.MultiSelect;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<FilterOption>> GetOptionsAsync(string? prefix, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<FilterOption>>(
        [
            .. Field.Choices.Select(choice => new FilterOption(choice.Id.Value.ToString(), DisplayName: choice.Name)),
            new FilterOption(ICustomFieldFilter.NoValue, "Filter_NoValue"),
        ]);

    /// <inheritdoc />
    public override ValueTask<IReadOnlyList<string>> GetFacetValuesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<string>>([.. Field.Choices.Select(choice => choice.Id.Value.ToString()), ICustomFieldFilter.NoValue]);

    /// <inheritdoc />
    public override FilterValue GetFacetValue(string value, FilterValue? current) => new MultiSelectValue([value]);

    /// <inheritdoc />
    public override FilterValue? Prune(FilterValue value)
    {
        if (value is not MultiSelectValue picked)
        {
            return null;
        }

        var kept = picked.Values.Where(text => text == ICustomFieldFilter.NoValue || Field.Choices.Any(choice => choice.Id.Value.ToString() == text)).ToList();
        return kept.Count == picked.Values.Count ? value : kept.Count == 0 ? null : new MultiSelectValue(kept);
    }

    /// <inheritdoc />
    public string ToItemsSql(IReadOnlyList<string> values, IFilterSql sql)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(sql);

        return string.Join(" UNION ALL ", values.Select((value, index) => value == ICustomFieldFilter.NoValue
            ? $"""SELECT n."item_id", {index.ToString(CultureInfo.InvariantCulture)} FROM "search_document" n WHERE n."item_id" NOT IN ({Items(sql, null)})"""
            : $"""SELECT v."item_id", {index.ToString(CultureInfo.InvariantCulture)} FROM "custom_value" v WHERE v."choice_id" = {sql.Parameter(value)}"""));
    }

    /// <inheritdoc />
    protected override string? ToSql(MultiSelectValue value, IFilterSql sql)
    {
        var choices = value.Values.Where(text => text != ICustomFieldFilter.NoValue).Select(sql.Parameter).ToList();
        var parts = new List<string>(2);
        if (choices.Count > 0)
        {
            var picked = string.Join(", ", choices);
            parts.Add(sql.HasSeveralCustomFields
                ? HasValue(sql, $"+v.\"choice_id\" IN ({picked})")
                : $"""{Item(sql)} IN (SELECT v."item_id" FROM "custom_value" v WHERE v."choice_id" IN ({picked}))""");
        }

        if (choices.Count < value.Values.Count)
        {
            parts.Add(Matches(sql, null, orNone: true));
        }

        return string.Join(" OR ", parts);
    }
}

/// <summary>
/// The filter of a rating field: a number of stars and up, or no rating. Its values are <c>1</c> to <c>5</c> and
/// <see cref="ICustomFieldFilter.NoValue"/>, one at a time.
/// </summary>
/// <param name="definition">The field.</param>
/// <param name="order">The filter's order.</param>
internal sealed class CustomRatingFilter(CustomFieldDefinition definition, int order) : CustomFieldFilter<MultiSelectValue>(definition, order), IListFacet, IItemsFacet
{
    private static readonly IReadOnlyList<string> Values =
        [.. Enumerable.Range(1, CustomFieldLimits.MaxRating).Select(stars => stars.ToString(CultureInfo.InvariantCulture)), ICustomFieldFilter.NoValue];

    private static readonly IReadOnlyList<FilterOption> Options =
        [.. Values.Select(value => new FilterOption(value, value == ICustomFieldFilter.NoValue ? "Filter_NoRating" : $"Filter_Rating_{value}"))];

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.SingleSelect;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<FilterOption>> GetOptionsAsync(string? prefix, CancellationToken cancellationToken) => ValueTask.FromResult(Options);

    /// <inheritdoc />
    public override ValueTask<IReadOnlyList<string>> GetFacetValuesAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Values);

    /// <inheritdoc />
    public override FilterValue GetFacetValue(string value, FilterValue? current) => new MultiSelectValue([value]);

    /// <inheritdoc />
    public override FilterValue? Prune(FilterValue value) => value is MultiSelectValue { Values: [var single] } && Values.Contains(single) ? value : null;

    /// <inheritdoc />
    public string ToItemsSql(IReadOnlyList<string> values, IFilterSql sql)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(sql);

        return string.Join(" UNION ALL ", values.Select((value, index) =>
        {
            var number = index.ToString(CultureInfo.InvariantCulture);
            return Stars(value) is { } stars
                ? $"""SELECT "item_id", {number} FROM ({Items(sql, $"v.\"number\" >= {sql.Parameter(stars)}")})"""
                : $"""SELECT n."item_id", {number} FROM "search_document" n WHERE n."item_id" NOT IN ({Items(sql, null)})""";
        }));
    }

    /// <inheritdoc />
    protected override string? ToSql(MultiSelectValue value, IFilterSql sql) =>
        value.Values is [var single] && Values.Contains(single)
            ? Matches(sql, Stars(single) is { } stars ? $"{Number(sql)} >= {sql.Parameter(stars)}" : null, orNone: single == ICustomFieldFilter.NoValue)
            : "0";

    private static int? Stars(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var stars) ? stars : null;
}
