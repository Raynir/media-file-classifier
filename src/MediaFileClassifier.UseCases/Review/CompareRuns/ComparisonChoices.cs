using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;

namespace MediaFileClassifier.UseCases.Review.CompareRuns;

/// <summary>
/// The user's choice on a field row of the comparison.
/// </summary>
/// <param name="Field">The field.</param>
/// <param name="Resolution">The chosen resolution; it must be one the row offers.</param>
public sealed record FieldChoice(DescriptiveField Field, FieldResolution Resolution);

/// <summary>
/// The user's choice on a tag chip of the comparison: ✓ follows the new run's change, ✕ doesn't.
/// </summary>
/// <param name="Tag">The tag.</param>
/// <param name="Accept"><see langword="true"/> for ✓, <see langword="false"/> for ✕.</param>
public sealed record TagChoice(TagName Tag, bool Accept);

/// <summary>
/// Turns the comparison's choices into metadata edits (E08-S06-T02), applied with
/// <see cref="EditMetadataCommand"/> like any other metadata change (E07-S01), so each one is recorded in the item's
/// provenance: a taken value or tag is Accepted from its run.
/// </summary>
public static class ComparisonChoices
{
    /// <summary>
    /// Builds the edits for the decided rows. Undecided rows are simply not passed, so they keep their suggestions. On a
    /// staged comparison (E08-S06-T03) the choices become one <see cref="MetadataEdit.ResolveStagedRun"/> per staged run,
    /// and they must be complete (<see cref="IsComplete"/>).
    /// </summary>
    /// <param name="comparison">The comparison the choices were made on.</param>
    /// <param name="fields">The field choices.</param>
    /// <param name="tags">The tag choices.</param>
    /// <param name="retainedPreviousRuns">How many previous runs to keep when a staged run is approved.</param>
    /// <returns>The edits, in field order then tag order.</returns>
    /// <exception cref="ArgumentException">A choice names a field or tag the comparison hasn't, or a resolution its row
    /// doesn't offer, or the choices on a staged comparison aren't complete.</exception>
    public static IReadOnlyList<MetadataEdit> ToEdits(
        RunComparison comparison,
        IEnumerable<FieldChoice> fields,
        IEnumerable<TagChoice> tags,
        int retainedPreviousRuns = 0)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(tags);

        var rows = Check(comparison, fields);
        var chips = Check(comparison, tags);
        if (comparison.IsStaged)
        {
            return StagedEdits(comparison, rows, chips, retainedPreviousRuns);
        }

        var edits = new List<MetadataEdit>();
        foreach (var (row, resolution) in rows)
        {
            edits.Add(resolution switch
            {
                FieldResolution.AcceptNew => new MetadataEdit.AcceptRunValue(row.Field, row.Runs.NewRun.Id),
                FieldResolution.RestorePrevious => new MetadataEdit.AcceptRunValue(row.Field, row.Runs.PreviousRun!.Id),
                _ => new MetadataEdit.DismissFieldSuggestion(row.Field),
            });
        }

        foreach (var (chip, accept) in chips)
        {
            edits.Add(ToEdit(chip, accept));
        }

        return edits;
    }

    /// <summary>
    /// Tells whether the choices on a staged comparison can be applied (DNEW-B2): every changed row and decidable chip is
    /// decided. When nothing is approved, the staged runs are discarded, so a row that can't be kept may stay undecided.
    /// A comparison that isn't staged takes any subset.
    /// </summary>
    /// <param name="comparison">The comparison.</param>
    /// <param name="fields">The field choices.</param>
    /// <param name="tags">The tag choices.</param>
    /// <returns>Whether Apply may run.</returns>
    public static bool IsComplete(RunComparison comparison, IEnumerable<FieldChoice> fields, IEnumerable<TagChoice> tags)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(tags);
        if (!comparison.IsStaged)
        {
            return true;
        }

        var decided = fields.ToDictionary(choice => choice.Field, choice => choice.Resolution);
        var decidedTags = tags.ToDictionary(choice => choice.Tag, choice => choice.Accept);
        var chipsDecided = comparison.Tags.Where(chip => chip.IsDecidable).All(chip => decidedTags.ContainsKey(chip.Tag));
        var approves = decided.Values.Any(resolution => resolution == FieldResolution.AcceptNew) || decidedTags.Values.Any(accept => accept);
        if (!approves)
        {
            return decided.Count + decidedTags.Count > 0
                && chipsDecided
                && comparison.Fields.Where(row => row.IsChanged && row.Resolutions.Contains(FieldResolution.KeepCurrent)).All(row => decided.ContainsKey(row.Field));
        }

        return chipsDecided && comparison.Fields.Where(row => row.IsChanged).All(row => decided.ContainsKey(row.Field));
    }

    private static List<(FieldComparison Row, FieldResolution Resolution)> Check(RunComparison comparison, IEnumerable<FieldChoice> fields) =>
        [.. fields.Select(choice =>
        {
            var row = comparison.Fields.FirstOrDefault(row => row.Field == choice.Field)
                ?? throw new ArgumentException($"The comparison has no {choice.Field} row.", nameof(fields));
            return row.Resolutions.Contains(choice.Resolution)
                ? (row, choice.Resolution)
                : throw new ArgumentException($"{choice.Field} doesn't offer {choice.Resolution}.", nameof(fields));
        })];

    private static List<(TagComparison Chip, bool Accept)> Check(RunComparison comparison, IEnumerable<TagChoice> tags) =>
        [.. tags.Select(choice =>
        {
            var chip = comparison.Tags.FirstOrDefault(chip => chip.Tag == choice.Tag)
                ?? throw new ArgumentException($"The comparison has no change on the tag '{choice.Tag}'.", nameof(tags));
            return chip.IsDecidable
                ? (chip, choice.Accept)
                : throw new ArgumentException($"The tag '{choice.Tag}' has nothing to decide.", nameof(tags));
        })];

    // One resolution per staged run with its rows and chips; a run with nothing approved is discarded (DNEW-B2). A run
    // with nothing to decide changes no value, so it is approved with the others, or discarded when nothing is approved.
    private static List<MetadataEdit> StagedEdits(
        RunComparison comparison,
        List<(FieldComparison Row, FieldResolution Resolution)> rows,
        List<(TagComparison Chip, bool Accept)> chips,
        int retainedPreviousRuns)
    {
        if (!IsComplete(comparison, rows.Select(row => new FieldChoice(row.Row.Field, row.Resolution)), chips.Select(chip => new TagChoice(chip.Chip.Tag, chip.Accept))))
        {
            throw new ArgumentException("A staged comparison is applied only when every change is decided.", nameof(rows));
        }

        var approves = rows.Any(row => row.Resolution == FieldResolution.AcceptNew) || chips.Any(chip => chip.Accept);
        return [.. comparison.Runs.Where(pair => pair.IsStaged).Select(pair => approves
            && !rows.Any(row => row.Row.Runs == pair) && !chips.Any(chip => chip.Chip.Runs == pair)
            ? new MetadataEdit.ApproveStagedRun(pair.NewRun.Id, retainedPreviousRuns)
            : (MetadataEdit)new MetadataEdit.ResolveStagedRun(
            pair.NewRun.Id,
            new StagedRunDecision(
                [.. rows.Where(row => row.Row.Runs == pair && row.Resolution == FieldResolution.AcceptNew).Select(row => row.Row.Field)],
                [.. rows.Where(row => row.Row.Runs == pair && row.Resolution == FieldResolution.KeepCurrent).Select(row => row.Row.Field)],
                [.. chips.Where(chip => chip.Chip.Runs == pair && chip.Accept).Select(chip => chip.Chip.Tag)],
                [.. chips.Where(chip => chip.Chip.Runs == pair && !chip.Accept).Select(chip => chip.Chip.Tag)]),
            retainedPreviousRuns))];
    }

    // DNEW-A3: on a tag the user doesn't own, ✕ on an added tag rejects it and ✕ on a dropped one keeps it as the
    // user's, Accepted from the previous run; ✓ on a dropped one rejects it too (DNEW-B7), so the removal is settled. A user-owned tag with a pending
    // suggestion follows or dismisses it (D362, D397).
    private static MetadataEdit ToEdit(TagComparison chip, bool accept) => (chip.Change, accept, chip.UserOrigin is null) switch
    {
        (TagChange.Added, true, _) => new MetadataEdit.AcceptRunTag(chip.Tag, chip.Runs.NewRun.Id),
        (TagChange.Added, false, true) => new MetadataEdit.RejectTag(chip.Tag),
        (TagChange.Removed, true, true) => new MetadataEdit.SettleRemovedTag(chip.Tag),
        (TagChange.Removed, false, true) => new MetadataEdit.AcceptRunTag(chip.Tag, chip.Runs.PreviousRun!.Id),
        (TagChange.Removed, true, false) => new MetadataEdit.AcceptTagSuggestion(chip.Tag),
        _ => new MetadataEdit.DismissTagSuggestion(chip.Tag),
    };
}
