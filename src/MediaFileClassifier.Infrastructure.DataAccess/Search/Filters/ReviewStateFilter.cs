using System.Globalization;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// The review state filter (E08-S01-T05, D625): Unreviewed, or Reviewed with the outcome Accepted, Edited or Rejected
/// (D619). Unreviewed is the review queue's rule (D623): an indexed item with AI results that isn't reviewed, so the
/// filter, the count and the dot agree. Several can be chosen; an item matches when it has any of them. Unknown values are ignored, and a value with
/// none known matches nothing.
/// </summary>
internal sealed class ReviewStateFilter : FilterDefinition<MultiSelectValue>, IFilterOptions
{
    /// <summary>
    /// The filter's ID.
    /// </summary>
    public const string FilterId = "review";

    /// <summary>
    /// Items not reviewed yet.
    /// </summary>
    public const string Unreviewed = "unreviewed";

    /// <summary>
    /// Items reviewed and accepted.
    /// </summary>
    public const string Accepted = "accepted";

    /// <summary>
    /// Items reviewed and edited.
    /// </summary>
    public const string Edited = "edited";

    /// <summary>
    /// Items reviewed and rejected.
    /// </summary>
    public const string Rejected = "rejected";

    private static readonly (string Value, string Key, ReviewOutcome? Outcome)[] Values =
    [
        (Unreviewed, "Filter_Review_Unreviewed", null),
        (Accepted, "Filter_Review_Accepted", ReviewOutcome.Accepted),
        (Edited, "Filter_Review_Edited", ReviewOutcome.Edited),
        (Rejected, "Filter_Review_Rejected", ReviewOutcome.Rejected),
    ];

    /// <inheritdoc />
    public override string Id => FilterId;

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_Review";

    /// <inheritdoc />
    public override int Order => 510;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.MultiSelect;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<FilterOption>> GetOptionsAsync(string? prefix, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<FilterOption>>([.. Values.Select(value => new FilterOption(value.Value, value.Key))]);

    /// <inheritdoc />
    protected override string? ToSql(MultiSelectValue value, IFilterSql sql)
    {
        var unreviewed = ((int)ReviewStatus.Unreviewed).ToString(CultureInfo.InvariantCulture);
        var reviewed = ((int)ReviewStatus.Reviewed).ToString(CultureInfo.InvariantCulture);
        var chosen = Values.Where(known => value.Values.Contains(known.Value, StringComparer.OrdinalIgnoreCase)).ToList();
        if (chosen.Count == 0)
        {
            return "0";
        }

        var outcomes = chosen.Where(known => known.Outcome is not null)
            .Select(known => ((int)known.Outcome!.Value).ToString(CultureInfo.InvariantCulture))
            .ToList();
        var parts = new List<string>();
        if (chosen.Any(known => known.Outcome is null))
        {
            var completed = ((int)AnalysisRunStatus.Completed).ToString(CultureInfo.InvariantCulture);
            var indexed = ((int)MediaItemStatus.Indexed).ToString(CultureInfo.InvariantCulture);
            parts.Add(
                $"""({sql.MediaItem("review_status")} = {unreviewed} AND {sql.MediaItem("status")} = {indexed} AND EXISTS (SELECT 1 FROM "analysis_run" r WHERE r."item_id" = {sql.MediaItem("id")} AND r."is_active" = 1 AND r."status" = {completed} AND r."rejected_at" IS NULL))""");
        }

        if (outcomes.Count > 0)
        {
            parts.Add($"({sql.MediaItem("review_status")} = {reviewed} AND {sql.MediaItem("review_outcome")} IN ({string.Join(", ", outcomes)}))");
        }

        return $"({string.Join(" OR ", parts)})";
    }
}
