using System.Globalization;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// The tag filter (E10-S03): items with all (AND) or any (OR) of the included tags, and none of the excluded ones. It
/// matches effective tags, as the item details show them (<see cref="EffectiveTagSql"/>): a rejected AI tag, or a tag of
/// a rejected or inactive run, never matches. Tags compare ignoring case and extra white space.
/// </summary>
/// <param name="session">The open library, whose tags the filter offers.</param>
internal sealed class TagsFilter(ILibrarySession session) : FilterDefinition<IncludeExcludeValue>, IListFacet, IItemsFacet
{
    /// <summary>
    /// The filter's ID.
    /// </summary>
    public const string FilterId = "tags";

    /// <summary>
    /// The most tags autocompletion offers.
    /// </summary>
    public const int OptionLimit = 20;

    /// <inheritdoc />
    public override string Id => FilterId;

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_Tags";

    /// <inheritdoc />
    public override int Order => 700;

    /// <inheritdoc />
    public override FilterGroup Group => FilterGroup.Content;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.IncludeExclude;

    /// <summary>
    /// Lists the effective tags that start with the typed text, ignoring case, most used first; nothing without an open
    /// library.
    /// </summary>
    /// <param name="prefix">The typed text, or <see langword="null"/> for the most used tags.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>Up to <see cref="OptionLimit"/> tags, each its own value and label.</returns>
    public async ValueTask<IReadOnlyList<FilterOption>> GetOptionsAsync(string? prefix, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library)
        {
            return [];
        }

        var tags = await library.Metadata.GetEffectiveTagsAsync(prefix, OptionLimit, cancellationToken).ConfigureAwait(false);
        return [.. tags.Select(tag => new FilterOption(tag.Tag.Value, DisplayName: tag.Tag.Value))];
    }

    /// <inheritdoc />
    public FilterValue GetFacetValue(string value, FilterValue? current) => new IncludeExcludeValue([value], null, matchAll: false);

    /// <inheritdoc />
    public FilterValue? GetFixedPart(FilterValue current) =>
        current is IncludeExcludeValue tags ? new IncludeExcludeValue(tags.MatchAll ? tags.Include : null, tags.Exclude, tags.MatchAll) : null;

    /// <summary>
    /// Gives no values: the caller names the suggestions it shows. Finding the most used tags takes seconds in a large
    /// library, and nothing shows them (MFC-767).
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

        // One index lookup per key and per tag form, as the condition below matches either.
        return string.Join(
            " UNION ALL ",
            values.SelectMany((tag, index) =>
            {
                var key = sql.Parameter(TagKeyGenerator.KeyOf(TagName.From(tag)));
                return new[] { "tag_key", "other_form_key" }.Select(column =>
                    $"""SELECT a."item_id", {index.ToString(CultureInfo.InvariantCulture)} FROM "tag_assignment" a WHERE a."{column}" = {key} AND {EffectiveTagSql.Condition("a")}""");
            }));
    }

    /// <inheritdoc />
    protected override string? ToSql(IncludeExcludeValue value, IFilterSql sql)
    {
        var conditions = new List<string>();
        var include = Keys(value.Include);
        if (include.Count > 0)
        {
            // All of them: one list per key, as a tag matches by its own key or by its other-language form's.
            conditions.AddRange(value.MatchAll
                ? include.Select(key => $"{sql.ItemId} IN {Items([key], sql)}")
                : [$"{sql.ItemId} IN {Items(include, sql)}"]);
        }

        var exclude = Keys(value.Exclude);
        if (exclude.Count > 0)
        {
            conditions.Add($"{sql.ItemId} NOT IN {Items(exclude, sql)}");
        }

        return string.Join(" AND ", conditions);
    }

    // tag_key and other_form_key are the tag and its other-language form in upper case (D071), so this ignores case in
    // every alphabet, and a tag in either language finds the tag.
    private static List<string> Keys(IEnumerable<string> tags) =>
        [.. tags.Select(tag => TagKeyGenerator.KeyOf(TagName.From(tag))).Distinct(StringComparer.Ordinal)];

    // The items with any of the tags, read once per search through the tag indexes. Testing each item's own tags instead
    // comes before the joined conditions, so it would run for every item of the library (MFC-767).
    private static string Items(IReadOnlyList<string> keys, IFilterSql sql)
    {
        var list = string.Join(", ", keys.Select(sql.Parameter).ToList());
        return "(" + string.Join(
            " UNION ALL ",
            new[] { "tag_key", "other_form_key" }.Select(column =>
                $"""SELECT a."item_id" FROM "tag_assignment" a WHERE a."{column}" IN ({list}) AND {EffectiveTagSql.Condition("a")}""")) + ")";
    }
}
