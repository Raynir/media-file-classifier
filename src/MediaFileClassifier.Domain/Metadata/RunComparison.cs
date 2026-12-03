using MediaFileClassifier.Domain.Analysis;

namespace MediaFileClassifier.Domain.Metadata;

/// <summary>
/// How a field row of the re-analysis comparison can be resolved (E08-S06-T02, DNEW-19).
/// </summary>
public enum FieldResolution
{
    /// <summary>
    /// The new run's value becomes the field's value, Accepted from the new run.
    /// </summary>
    AcceptNew,

    /// <summary>
    /// The user value stays and its suggestion is dismissed. Offered only on fields with a user value (DNEW-A2).
    /// </summary>
    KeepCurrent,

    /// <summary>
    /// The previous run's value becomes the field's value, Accepted from the previous run.
    /// </summary>
    RestorePrevious,
}

/// <summary>
/// Whether a tag of the comparison is new in the new run or gone from it, against the previous run.
/// </summary>
public enum TagChange
{
    Added,
    Removed,
}

/// <summary>
/// An analyzer's runs being compared: its active run and its newest retained previous run.
/// </summary>
/// <param name="Analyzer">The analyzer.</param>
/// <param name="NewRun">The active run.</param>
/// <param name="PreviousRun">The newest retained previous run, or <see langword="null"/> when none is kept. For a staged
/// pair, the active run: the current results.</param>
/// <remarks>A staged pair (E08-S06-T03) compares the analyzer's staged run (<paramref name="NewRun"/>) with its current
/// active run (<paramref name="PreviousRun"/>).</remarks>
public sealed record RunPair(string Analyzer, AnalysisRun NewRun, AnalysisRun? PreviousRun)
{
    /// <summary>
    /// Gets a value indicating whether the new run is staged, so approving it is what changes the item.
    /// </summary>
    public bool IsStaged => NewRun.IsStaged;
}

/// <summary>
/// One field of the re-analysis comparison (E08-S06-T01): the previous run's value, the new run's value and the user
/// value, each <see langword="null"/> when there is none.
/// </summary>
/// <param name="Field">The field.</param>
/// <param name="Runs">The runs of the analyzer that gives the field (DNEW-A4).</param>
/// <param name="Previous">The previous run's value.</param>
/// <param name="New">The new run's value.</param>
/// <param name="UserValue">The user value, Edited or Accepted.</param>
public sealed record FieldComparison(DescriptiveField Field, RunPair Runs, FieldValue? Previous, FieldValue? New, UserFieldValue? UserValue)
{
    /// <summary>
    /// Gets a value indicating whether the previous run is kept (retention may be 0, "Not kept").
    /// </summary>
    public bool IsPreviousKept => Runs.PreviousRun is not null;

    /// <summary>
    /// Gets a value indicating whether the user value has a new AI suggestion from this analyzer's new run.
    /// </summary>
    public bool HasSuggestion => UserValue?.SuggestionRunId is { } runId && runId == Runs.NewRun.Id;

    /// <summary>
    /// Gets a value indicating whether the row needs a decision: the two runs differ, or the user value has a suggestion.
    /// </summary>
    public bool IsChanged => Runs.IsStaged ? Previous != New : (IsPreviousKept && Previous != New) || HasSuggestion;

    /// <summary>
    /// Gets what the field has now: the user value, or the new run's value.
    /// </summary>
    public FieldValue? Current => UserValue?.Value ?? (Runs.IsStaged ? Previous : New);

    /// <summary>
    /// Gets the resolutions the row offers: Accept new when the new run gives a value, Keep current when there is a
    /// user value, and Restore previous when the previous value is kept and differs from the current one (DNEW-A2).
    /// </summary>
    public IReadOnlyList<FieldResolution> Resolutions
    {
        get
        {
            // A staged row is approved or kept (DNEW-B2); keeping needs a current value to keep. Approving a value the
            // run dropped changes nothing on a user-owned field, so that row is only kept.
            if (Runs.IsStaged)
            {
                return Current is null ? [FieldResolution.AcceptNew]
                    : New is null && UserValue is not null ? [FieldResolution.KeepCurrent]
                    : [FieldResolution.AcceptNew, FieldResolution.KeepCurrent];
            }

            var result = new List<FieldResolution>();
            if (New is not null)
            {
                result.Add(FieldResolution.AcceptNew);
            }

            if (UserValue is not null)
            {
                result.Add(FieldResolution.KeepCurrent);
            }

            if (IsPreviousKept && Previous is not null && Previous != Current)
            {
                result.Add(FieldResolution.RestorePrevious);
            }

            return result;
        }
    }
}

/// <summary>
/// A tag the new run added or dropped against the previous run (E08-S06-T01), with what the user has.
/// </summary>
/// <param name="Tag">The tag.</param>
/// <param name="Change">Added or removed by the new run.</param>
/// <param name="Runs">The analyzer's runs.</param>
/// <param name="UserOrigin">How the user owns the tag, or <see langword="null"/> when they don't.</param>
/// <param name="Suggestion">The tag's pending suggestion, if any (D362).</param>
/// <param name="AcceptedFrom">The analyzer the user's tag was accepted from, if the user accepted it from a run.</param>
public sealed record TagComparison(TagName Tag, TagChange Change, RunPair Runs, UserValueOrigin? UserOrigin, TagSuggestionKind? Suggestion, string? AcceptedFrom = null)
{
    /// <summary>
    /// Gets a value indicating whether the chip offers ✓ and ✕. A user-owned tag without a pending suggestion is shown
    /// for information only: the user already decided about it. On a staged run, a user-owned tag the run drops is
    /// decidable too when the user accepted it from that analyzer, since approving the run raises a Removed suggestion
    /// on it; a tag the user typed gets none, so it stays for information.
    /// </summary>
    public bool IsDecidable => UserOrigin is null || Suggestion is not null || (Runs.IsStaged && Change == TagChange.Removed && AcceptedFrom == Runs.Analyzer);
}

/// <summary>
/// The re-analysis comparison of an item (E08-S06-T01): every AI field and the tag differences, per analyzer pair.
/// </summary>
/// <param name="Runs">The analyzers' run pairs, newest active run first.</param>
/// <param name="Fields">Every field a compared run gives, in field order.</param>
/// <param name="Tags">Tags added or dropped by a new run, in tag order.</param>
/// <param name="UnchangedTags">Tags both runs give.</param>
public sealed record RunComparison(
    IReadOnlyList<RunPair> Runs,
    IReadOnlyList<FieldComparison> Fields,
    IReadOnlyList<TagComparison> Tags,
    IReadOnlyList<TagName> UnchangedTags)
{
    /// <summary>
    /// Gets a value indicating whether anything needs a decision. When not, the view says the runs agree.
    /// </summary>
    public bool HasDifferences => Fields.Any(row => row.IsChanged) || Tags.Count > 0;

    /// <summary>
    /// Gets a value indicating whether the comparison is of staged runs against the current results (E08-S06-T03).
    /// </summary>
    public bool IsStaged => Runs.Any(pair => pair.IsStaged);
}
