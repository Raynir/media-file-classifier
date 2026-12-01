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
    /// Builds the edits for the decided rows. Undecided rows are simply not passed, so they keep their suggestions.
    /// </summary>
    /// <param name="comparison">The comparison the choices were made on.</param>
    /// <param name="fields">The field choices.</param>
    /// <param name="tags">The tag choices.</param>
    /// <returns>The edits, in field order then tag order.</returns>
    /// <exception cref="ArgumentException">A choice names a field or tag the comparison hasn't, or a resolution its row doesn't offer.</exception>
    public static IReadOnlyList<MetadataEdit> ToEdits(RunComparison comparison, IEnumerable<FieldChoice> fields, IEnumerable<TagChoice> tags)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(tags);

        var edits = new List<MetadataEdit>();
        foreach (var choice in fields)
        {
            var row = comparison.Fields.FirstOrDefault(row => row.Field == choice.Field)
                ?? throw new ArgumentException($"The comparison has no {choice.Field} row.", nameof(fields));
            if (!row.Resolutions.Contains(choice.Resolution))
            {
                throw new ArgumentException($"{choice.Field} doesn't offer {choice.Resolution}.", nameof(fields));
            }

            edits.Add(choice.Resolution switch
            {
                FieldResolution.AcceptNew => new MetadataEdit.AcceptRunValue(row.Field, row.Runs.NewRun.Id),
                FieldResolution.RestorePrevious => new MetadataEdit.AcceptRunValue(row.Field, row.Runs.PreviousRun!.Id),
                _ => new MetadataEdit.DismissFieldSuggestion(row.Field),
            });
        }

        foreach (var choice in tags)
        {
            var chip = comparison.Tags.FirstOrDefault(chip => chip.Tag == choice.Tag)
                ?? throw new ArgumentException($"The comparison has no change on the tag '{choice.Tag}'.", nameof(tags));
            if (!chip.IsDecidable)
            {
                throw new ArgumentException($"The tag '{choice.Tag}' has nothing to decide.", nameof(tags));
            }

            if (ToEdit(chip, choice.Accept) is { } edit)
            {
                edits.Add(edit);
            }
        }

        return edits;
    }

    // DNEW-A3: on a tag the user doesn't own, ✕ on an added tag rejects it and ✕ on a dropped one keeps it as the
    // user's, Accepted from the previous run; ✓ on a dropped one has nothing to write. A user-owned tag with a pending
    // suggestion follows or dismisses it (D362, D397).
    private static MetadataEdit? ToEdit(TagComparison chip, bool accept) => (chip.Change, accept, chip.UserOrigin is null) switch
    {
        (TagChange.Added, true, _) => new MetadataEdit.AcceptRunTag(chip.Tag, chip.Runs.NewRun.Id),
        (TagChange.Added, false, _) => new MetadataEdit.RejectTag(chip.Tag),
        (TagChange.Removed, true, true) => null,
        (TagChange.Removed, false, true) => new MetadataEdit.AcceptRunTag(chip.Tag, chip.Runs.PreviousRun!.Id),
        (TagChange.Removed, true, false) => new MetadataEdit.AcceptTagSuggestion(chip.Tag),
        _ => new MetadataEdit.DismissTagSuggestion(chip.Tag),
    };
}
