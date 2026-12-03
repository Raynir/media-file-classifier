using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.UseCases.Metadata.EditMetadata;

/// <summary>
/// The edits of the New suggestions queue (E08-S06-T03, T04): staged runs and the bulk suggestion actions. They act on
/// whatever each item has, so one edit fits every item of a bulk action.
/// </summary>
public abstract partial record MetadataEdit
{
    /// <summary>
    /// Gets a value indicating whether the edit can change any field and the tags, so a notification names them all.
    /// </summary>
    internal virtual bool ChangesEverything => false;

    /// <summary>
    /// Applies the row choices of a staged comparison (<see cref="ItemMetadata.ResolveStagedRun"/>, DNEW-B2). An item
    /// whose staged run was replaced or resolved meanwhile is left as it is.
    /// </summary>
    /// <param name="RunId">The staged run.</param>
    /// <param name="Decision">The approved and kept rows and tags.</param>
    /// <param name="RetainedPreviousRuns">How many previous runs of the analyzer to keep.</param>
    public sealed record ResolveStagedRun(Id<AnalysisRun> RunId, StagedRunDecision Decision, int RetainedPreviousRuns) : MetadataEdit
    {
        internal override bool ChangesEverything => true;

        internal override bool ApplyTo(ItemMetadata metadata, DateTimeOffset now)
        {
            if (!metadata.Runs.Any(run => run.Id == RunId && run.IsStaged))
            {
                return false;
            }

            metadata.ResolveStagedRun(RunId, Decision, RetainedPreviousRuns, now);
            return true;
        }
    }

    /// <summary>
    /// Approves one staged run as a whole, as a normal re-analysis (a staged run with nothing to decide, applied with
    /// the comparison's other choices). Like <see cref="ResolveStagedRun"/>, it leaves the review state alone.
    /// </summary>
    /// <param name="RunId">The staged run.</param>
    /// <param name="RetainedPreviousRuns">How many previous runs of the analyzer to keep.</param>
    public sealed record ApproveStagedRun(Id<AnalysisRun> RunId, int RetainedPreviousRuns) : MetadataEdit
    {
        internal override bool ChangesEverything => true;

        internal override bool ApplyTo(ItemMetadata metadata, DateTimeOffset now)
        {
            if (metadata.Runs.FirstOrDefault(run => run.Id == RunId && run.IsStaged) is not { } staged)
            {
                return false;
            }

            metadata.ApproveStagedRun(staged.Analyzer, RetainedPreviousRuns);
            return true;
        }
    }

    /// <summary>
    /// Settles a tag the new run dropped by rejecting it (✓ on an untouched −removed chip, DNEW-B7): the tombstone keeps
    /// later runs from adding it again. Unlike <see cref="RejectTag"/> it applies to a tag the item no longer shows. A tag
    /// the file still gives is left alone, since a tombstone would hide it from the file too.
    /// </summary>
    /// <param name="Tag">The tag.</param>
    public sealed record SettleRemovedTag(TagName Tag) : MetadataEdit
    {
        internal override bool ApplyTo(ItemMetadata metadata, DateTimeOffset now)
        {
            if (metadata.Rejections.Any(rejection => rejection.Tag == Tag)
                || metadata.Tags.Any(assignment => assignment.Source == MetadataSource.Technical && assignment.Tag == Tag))
            {
                return false;
            }

            metadata.RejectTag(Tag, now);
            return true;
        }
    }

    /// <summary>
    /// Approves every staged run of the item as a normal re-analysis (Approve all…, DNEW-B3).
    /// </summary>
    /// <param name="RetainedPreviousRuns">How many previous runs of each analyzer to keep.</param>
    /// <param name="EffectiveValuesChanged">Called with each item whose effective values the approval changed, so it can
    /// go back to review (D021).</param>
    public sealed record ApproveStagedRuns(int RetainedPreviousRuns, Action<Id<MediaItem>>? EffectiveValuesChanged = null) : MetadataEdit
    {
        internal override bool ChangesEverything => true;

        internal override bool ApplyTo(ItemMetadata metadata, DateTimeOffset now)
        {
            var staged = metadata.Runs.Where(run => run.IsStaged).Select(run => run.Analyzer).ToList();
            var changed = false;
            foreach (var analyzer in staged)
            {
                changed |= metadata.ApproveStagedRun(analyzer, RetainedPreviousRuns).EffectiveValuesChanged;
            }

            if (changed)
            {
                EffectiveValuesChanged?.Invoke(metadata.ItemId);
            }

            return staged.Count > 0;
        }
    }

    /// <summary>
    /// Discards every staged run of the item; its values stay as they are (Discard all…).
    /// </summary>
    public sealed record DiscardStagedRuns : MetadataEdit
    {
        internal override bool ApplyTo(ItemMetadata metadata, DateTimeOffset now)
        {
            var staged = metadata.Runs.Where(run => run.IsStaged).Select(run => run.Analyzer).ToList();
            foreach (var analyzer in staged)
            {
                metadata.DiscardStagedRun(analyzer);
            }

            return staged.Count > 0;
        }
    }

    /// <summary>
    /// Follows every pending suggestion of the item: flagged fields take the new value, tag suggestions are accepted
    /// (Accept all new suggestions…, DNEW-22).
    /// </summary>
    public sealed record AcceptAllSuggestions : MetadataEdit
    {
        internal override bool ChangesEverything => true;

        internal override bool ApplyTo(ItemMetadata metadata, DateTimeOffset now)
        {
            var fields = metadata.UserValues.Where(value => value.HasNewAiSuggestion && metadata.GetSuggestedValue(value.Field) is not null)
                .Select(value => value.Field).ToList();
            var tags = metadata.TagSuggestions.Select(suggestion => suggestion.Tag).ToList();
            foreach (var field in fields)
            {
                metadata.AcceptSuggestion(field, now);
            }

            foreach (var tag in tags)
            {
                metadata.AcceptTagSuggestion(tag, now);
            }

            return fields.Count > 0 || tags.Count > 0;
        }
    }

    /// <summary>
    /// Dismisses every pending suggestion of the item, keeping its current values (Dismiss all…, DNEW-22).
    /// </summary>
    public sealed record DismissAllSuggestions : MetadataEdit
    {
        internal override bool ChangesEverything => true;

        internal override bool ApplyTo(ItemMetadata metadata, DateTimeOffset now)
        {
            var fields = metadata.UserValues.Where(value => value.HasNewAiSuggestion).Select(value => value.Field).ToList();
            var tags = metadata.TagSuggestions.Select(suggestion => suggestion.Tag).ToList();
            foreach (var field in fields)
            {
                metadata.DismissSuggestion(field);
            }

            foreach (var tag in tags)
            {
                metadata.DismissTagSuggestion(tag);
            }

            return fields.Count > 0 || tags.Count > 0;
        }
    }
}
