using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Domain.Metadata;

/// <summary>
/// Staged runs (E08-S06-T03): a re-analysis whose results are stored for review and change nothing until the user
/// approves them. An analyzer has at most one staged run, and any newer run of the analyzer replaces it (DNEW-B4).
/// </summary>
public sealed partial class ItemMetadata
{
    /// <summary>
    /// Gets a value indicating whether an analyzer of the item has a staged run waiting for approval.
    /// </summary>
    public bool HasStagedRun => runs.Any(run => run.IsStaged);

    /// <summary>
    /// Gets an analyzer's staged run.
    /// </summary>
    /// <param name="analyzer">Analyzer key.</param>
    /// <returns>The staged run, or <see langword="null"/>.</returns>
    public AnalysisRun? GetStagedRun(string analyzer) =>
        runs.FirstOrDefault(run => run.IsStaged && run.Analyzer == analyzer);

    /// <summary>
    /// Stores a completed re-analysis as staged (E08-S06-T03): its values and tags are kept with the run, but no
    /// effective value, suggestion or previous run changes. An older staged run of the analyzer is replaced.
    /// </summary>
    /// <param name="run">The completed run.</param>
    /// <param name="values">Field values the run produced.</param>
    /// <param name="runTags">AI tag assignments the run produced.</param>
    /// <returns>The replaced staged run, if any, as pruned; the effective values never change.</returns>
    public RunApplication StageRun(AnalysisRun run, IEnumerable<AiFieldValue> values, IEnumerable<TagAssignment> runTags)
    {
        var (newValues, newTags) = CheckNewRun(run, values, runTags);

        var superseded = RemoveStagedRun(run.Analyzer);
        run.Stage();
        runs.Add(run);
        aiValues.AddRange(newValues);
        tags.AddRange(newTags);

        return new RunApplication(superseded is { } id ? [id] : [], false);
    }

    /// <summary>
    /// Approves an analyzer's staged run as a whole: it is applied exactly as an unstaged re-analysis would have been
    /// (<see cref="ApplyRun"/>), so user-owned fields keep their values and get suggestions (DNEW-B3).
    /// </summary>
    /// <param name="analyzer">Analyzer key.</param>
    /// <param name="retainedPreviousRuns">How many previous runs of the analyzer to keep.</param>
    /// <returns>The pruned runs, and whether the effective values changed.</returns>
    /// <exception cref="InvalidOperationException">The analyzer has no staged run.</exception>
    public RunApplication ApproveStagedRun(string analyzer, int retainedPreviousRuns)
    {
        var staged = GetStagedRun(analyzer) ?? throw new InvalidOperationException($"Analyzer {analyzer} has no staged run.");
        var stagedValues = GetRunValues(staged.Id);
        var stagedTags = GetRunTags(staged.Id);
        RemoveRun(staged.Id);

        return ApplyRun(staged, stagedValues, stagedTags, retainedPreviousRuns);
    }

    /// <summary>
    /// Discards an analyzer's staged run with its values and tags; the item stays as it is.
    /// </summary>
    /// <param name="analyzer">Analyzer key.</param>
    /// <returns>Whether there was a staged run.</returns>
    public bool DiscardStagedRun(string analyzer) => RemoveStagedRun(analyzer) is not null;

    /// <summary>
    /// Applies the per-row choices of a staged comparison (E08-S06-T03, DNEW-B2). With nothing approved the staged run
    /// is discarded. Otherwise the run is approved, and what the user kept stays: an untouched field or a tag the new
    /// run drops is pinned as Accepted from the run whose value the item shows, a tag the new run adds is rejected (DNEW-A3), and the
    /// suggestions the approval raises on kept user values are dismissed. An approved row with a user value takes the
    /// new run's value, Accepted from it.
    /// </summary>
    /// <param name="runId">The staged run.</param>
    /// <param name="decision">The approved and kept rows and tags.</param>
    /// <param name="retainedPreviousRuns">How many previous runs of the analyzer to keep.</param>
    /// <param name="now">Current time.</param>
    /// <returns>Whether the staged run was approved (rather than discarded).</returns>
    /// <exception cref="InvalidOperationException">The run isn't a staged run of the item.</exception>
    public bool ResolveStagedRun(Id<AnalysisRun> runId, StagedRunDecision decision, int retainedPreviousRuns, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(decision);
        var staged = runs.FirstOrDefault(run => run.Id == runId && run.IsStaged)
            ?? throw new InvalidOperationException($"Run {runId} isn't a staged run of item {ItemId}.");
        if (decision.ApprovedFields.Count == 0 && decision.ApprovedTags.Count == 0)
        {
            RemoveRun(staged.Id);
            return false;
        }

        var current = GetCurrentRun(staged.Analyzer);
        var currentTags = current is null ? [] : GetRunTags(current.Id).Select(tag => tag.Tag).ToHashSet();
        var stagedTags = GetRunTags(staged.Id).Select(tag => tag.Tag).ToHashSet();
        // Keep current pins the value the item shows now, which may come from another analyzer's newer run.
        foreach (var field in decision.KeptFields.Where(field => !userValues.ContainsKey(field)))
        {
            if (GetLatestAiValue(field) is { } shown)
            {
                AcceptRunValue(field, shown.RunId, now);
            }
        }

        var keptTags = decision.KeptTags.Where(tag => !HasUserTag(tag)).ToList();
        foreach (var tag in keptTags.Where(tag => current is not null && currentTags.Contains(tag) && !stagedTags.Contains(tag)))
        {
            AcceptRunTag(tag, current!.Id, now);
        }

        ApproveStagedRun(staged.Analyzer, retainedPreviousRuns);

        foreach (var tag in keptTags.Where(tag => stagedTags.Contains(tag) && !currentTags.Contains(tag)))
        {
            RejectTag(tag, now);
        }

        foreach (var field in decision.KeptFields.Where(field => userValues.TryGetValue(field, out var user) && user.SuggestionRunId == staged.Id))
        {
            DismissSuggestion(field);
        }

        foreach (var field in decision.ApprovedFields.Where(field => userValues.ContainsKey(field)
            && aiValues.Any(value => value.RunId == staged.Id && value.Field == field)))
        {
            AcceptRunValue(field, staged.Id, now);
        }

        foreach (var tag in decision.ApprovedTags.Where(tag => tagSuggestions.TryGetValue(tag, out var suggestion) && suggestion.RunId == staged.Id))
        {
            AcceptTagSuggestion(tag, now);
        }

        foreach (var tag in decision.KeptTags.Where(tag => tagSuggestions.TryGetValue(tag, out var suggestion) && suggestion.RunId == staged.Id))
        {
            DismissTagSuggestion(tag);
        }

        return true;
    }

    // The checks every new run passes, staged or not.
    private (List<AiFieldValue> Values, List<TagAssignment> Tags) CheckNewRun(
        AnalysisRun run,
        IEnumerable<AiFieldValue> values,
        IEnumerable<TagAssignment> runTags)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(runTags);
        EnsureItem(run.ItemId);
        if (run.Status != AnalysisRunStatus.Completed)
        {
            throw new InvalidOperationException($"Run {run.Id} isn't completed.");
        }

        if (runs.Any(existing => existing.Id == run.Id))
        {
            throw new InvalidOperationException($"Run {run.Id} is already applied.");
        }

        var newValues = values.ToList();
        var newTags = runTags.ToList();
        if (newValues.Any(value => value.RunId != run.Id) || newTags.Any(tag => tag.Source != MetadataSource.AI || tag.RunId != run.Id))
        {
            throw new ArgumentException($"Every value and tag must belong to run {run.Id}.", nameof(values));
        }

        return (newValues, newTags);
    }

    private Id<AnalysisRun>? RemoveStagedRun(string analyzer)
    {
        if (GetStagedRun(analyzer) is not { } staged)
        {
            return null;
        }

        RemoveRun(staged.Id);
        return staged.Id;
    }

    // A staged run never raises suggestions, so removing it leaves the user layer alone.
    private void RemoveRun(Id<AnalysisRun> runId)
    {
        runs.RemoveAll(run => run.Id == runId);
        aiValues.RemoveAll(value => value.RunId == runId);
        tags.RemoveAll(tag => tag.Source == MetadataSource.AI && tag.RunId == runId);
    }
}
