using MediaFileClassifier.Domain.Analysis;

namespace MediaFileClassifier.Domain.Metadata;

/// <summary>
/// The re-analysis comparison (E08-S06-T01): previous run against new run against the user value.
/// </summary>
public sealed partial class ItemMetadata
{
    /// <summary>
    /// Compares each analyzer's active run with its newest retained previous run (E08-S06-T01). A field is compared
    /// with the runs of the newest active analyzer that gives it (DNEW-A4); rejected tags are left out. While a staged run
    /// waits (E08-S06-T03), the comparison is of each staged run against its analyzer's current active run instead.
    /// </summary>
    /// <returns>The comparison, or <see langword="null"/> when no analyzer has an active run.</returns>
    public RunComparison? CompareRuns()
    {
        var pairs = HasStagedRun
            ? NewestFirst(runs.Where(run => run.IsStaged)).Select(run => new RunPair(run.Analyzer, run, GetCurrentRun(run.Analyzer))).ToList()
            : NewestFirst(runs.Where(run => run.ProvidesAiLayer))
                .Select(run => new RunPair(run.Analyzer, run, GetPreviousRuns(run.Analyzer).FirstOrDefault(previous => previous.Status == AnalysisRunStatus.Completed)))
                .ToList();
        if (pairs.Count == 0)
        {
            return null;
        }

        var fields = new Dictionary<DescriptiveField, FieldComparison>();
        foreach (var pair in pairs)
        {
            var newValues = GetRunValues(pair.NewRun.Id).ToDictionary(value => value.Field, value => value.Value);
            var previousValues = pair.PreviousRun is null
                ? []
                : GetRunValues(pair.PreviousRun.Id).ToDictionary(value => value.Field, value => value.Value);
            foreach (var field in newValues.Keys.Union(previousValues.Keys).Where(field => !fields.ContainsKey(field)))
            {
                fields[field] = new FieldComparison(
                    field,
                    pair,
                    previousValues.GetValueOrDefault(field),
                    newValues.GetValueOrDefault(field),
                    GetUserValue(field));
            }
        }

        var changes = new Dictionary<TagName, TagComparison>();
        var unchanged = new HashSet<TagName>();
        foreach (var pair in pairs)
        {
            var given = GetRunTags(pair.NewRun.Id).Select(tag => tag.Tag).Where(tag => !rejections.ContainsKey(tag)).ToHashSet();
            if (pair.PreviousRun is null)
            {
                unchanged.UnionWith(given);
                continue;
            }

            var before = GetRunTags(pair.PreviousRun.Id).Select(tag => tag.Tag).Where(tag => !rejections.ContainsKey(tag)).ToHashSet();
            unchanged.UnionWith(given.Intersect(before));
            foreach (var (tag, change) in given.Except(before).Select(tag => (tag, TagChange.Added))
                .Concat(before.Except(given).Select(tag => (tag, TagChange.Removed))))
            {
                changes.TryAdd(tag, new TagComparison(tag, change, pair, GetUserTag(tag)?.Origin, GetTagSuggestion(tag)?.Kind, GetUserTag(tag)?.AcceptedFrom?.Analyzer));
            }
        }

        unchanged.ExceptWith(changes.Keys);
        return new RunComparison(
            pairs,
            [.. fields.Values.OrderBy(field => field.Field)],
            [.. changes.Values.OrderBy(tag => tag.Tag.Value, StringComparer.OrdinalIgnoreCase)],
            [.. unchanged.OrderBy(tag => tag.Value, StringComparer.OrdinalIgnoreCase)]);
    }

    // The run whose results are effective now: the active run unless it was rejected.
    private AnalysisRun? GetCurrentRun(string analyzer) => GetActiveRun(analyzer) is { ProvidesAiLayer: true } run ? run : null;

    private TagAssignment? GetUserTag(TagName tag) =>
        tags.FirstOrDefault(assignment => assignment.Source == MetadataSource.User && assignment.Tag == tag);
}
