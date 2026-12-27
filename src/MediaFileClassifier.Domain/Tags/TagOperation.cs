using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Domain.Tags;

/// <summary>
/// A rename, merge or delete of tags in the whole library (E07-S05-T02, D1181), kept after it ended so that it can be
/// continued or undone.
/// </summary>
public sealed record TagOperation
{
    /// <summary>
    /// Gets the row; later operations have higher numbers.
    /// </summary>
    public long Id { get; init; }

    /// <summary>
    /// Gets the operation's ID, also in the edit history, where it has an entry once an item changed.
    /// </summary>
    public Id<MetadataOperation> OperationId { get; init; } = Id<MetadataOperation>.New();

    /// <summary>
    /// Gets what it does: a rename, a merge or a delete.
    /// </summary>
    public MetadataOperationKind Kind { get; init; }

    /// <summary>
    /// Gets the tags it renames, merges or deletes.
    /// </summary>
    public required IReadOnlyList<TagName> Sources { get; init; }

    /// <summary>
    /// Gets the name they become; <see langword="null"/> for a delete.
    /// </summary>
    public TagName? Target { get; init; }

    /// <summary>
    /// Gets the target's written other-language form, if it has one. It's looked up when the operation starts.
    /// </summary>
    public string? OtherForm { get; init; }

    /// <summary>
    /// Gets a value indicating whether a delete also blocks the tags (D1176).
    /// </summary>
    public bool Blocks { get; init; }

    /// <summary>
    /// Gets how far it is.
    /// </summary>
    public TagOperationState State { get; init; }

    /// <summary>
    /// Gets what it waits to do; <see langword="null"/> when it waits for nothing. Operations run one after another.
    /// </summary>
    public TagOperationAction? Waiting { get; init; }

    /// <summary>
    /// Gets the job that runs it, or ran it last.
    /// </summary>
    public Id<ProcessingJob>? JobId { get; init; }

    /// <summary>
    /// Gets when the user asked for it.
    /// </summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// Gets when it was last asked for, started or ended. The one that waits longest runs next.
    /// </summary>
    public DateTimeOffset ChangedAt { get; init; }

    /// <summary>
    /// Gets how many items showed one of the tags when it first started. Hidden and excluded items, and items where only an
    /// earlier AI run has the tag, change too but aren't counted.
    /// </summary>
    public int TotalItems { get; init; }

    /// <summary>
    /// Gets how many of <see cref="TotalItems"/> it changed. It's up to date once the operation stopped or ended.
    /// </summary>
    public int ChangedItems { get; init; }

    /// <summary>
    /// Gets how many items its undo put back.
    /// </summary>
    public int RestoredItems { get; init; }

    /// <summary>
    /// Gets how many items its undo left alone because they changed since.
    /// </summary>
    public int SkippedItems { get; init; }

    /// <summary>
    /// Gets what it did to the tag rules and hasn't taken back.
    /// </summary>
    public IReadOnlyList<TagRuleChange> RuleChanges { get; init; } = [];

    /// <summary>
    /// Gets a value indicating whether it runs or waits, so nothing else can be asked of it but to stop.
    /// </summary>
    public bool IsActive => Waiting is not null || State is TagOperationState.Running or TagOperationState.Undoing;

    /// <summary>
    /// Gets a value indicating whether it can go on where it stopped.
    /// </summary>
    public bool CanContinue => Waiting is null && State is (TagOperationState.Stopped or TagOperationState.Failed);

    /// <summary>
    /// Gets a value indicating whether it can be undone, or its undo can go on.
    /// </summary>
    public bool CanUndo => Waiting is null
        && State is (TagOperationState.Completed or TagOperationState.Stopped or TagOperationState.Failed or TagOperationState.UndoStopped);

    /// <summary>
    /// Asks for the operation to run or be undone. It then waits for its turn.
    /// </summary>
    /// <param name="action">What to do.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The waiting operation, or <see langword="null"/> if it can't do that now.</returns>
    public TagOperation? Ask(TagOperationAction action, DateTimeOffset now) =>
        (action == TagOperationAction.Run ? CanContinue : CanUndo) ? this with { Waiting = action, JobId = null, ChangedAt = now } : null;

    /// <summary>
    /// Starts what the operation waits for. The rules change now, so an analysis that runs meanwhile follows them (D1181):
    /// a rename or merge adds its rules, a blocking delete its blocks, and an undo takes them back.
    /// </summary>
    /// <param name="rules">The rules now.</param>
    /// <param name="jobId">The job that runs it.</param>
    /// <param name="otherForm">The target's written other-language form, if any.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The started operation with the rules, or <see langword="null"/> if it waits for nothing.</returns>
    public (TagOperation Operation, TagRuleSet Rules)? Begin(TagRuleSet rules, Id<ProcessingJob> jobId, string? otherForm, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var begun = this with { Waiting = null, JobId = jobId, ChangedAt = now };
        if (Waiting == TagOperationAction.Undo)
        {
            return (begun with { State = TagOperationState.Undoing, RuleChanges = [] }, rules.Revert(RuleChanges));
        }

        if (Waiting != TagOperationAction.Run)
        {
            return null;
        }

        var changed = Target is { } target ? rules.Merge(Sources, target, otherForm, now) : Blocks ? rules.Block(Sources, now) : rules;
        return (begun with { State = TagOperationState.Running, OtherForm = otherForm, RuleChanges = rules.ChangesTo(changed) }, changed);
    }

    /// <summary>
    /// Ends the operation or its undo. One that didn't complete takes its rules back.
    /// </summary>
    /// <param name="rules">The rules now.</param>
    /// <param name="isComplete">Whether every item is done.</param>
    /// <param name="hasFailed">Whether an error ended it.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The ended operation with the rules, or <see langword="null"/> if it wasn't running.</returns>
    public (TagOperation Operation, TagRuleSet Rules)? End(TagRuleSet rules, bool isComplete, bool hasFailed, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var ended = this with { ChangedAt = now };
        return State switch
        {
            TagOperationState.Running when isComplete => (ended with { State = TagOperationState.Completed }, rules),
            TagOperationState.Running => (
                ended with { State = hasFailed ? TagOperationState.Failed : TagOperationState.Stopped, RuleChanges = [] },
                rules.Revert(RuleChanges)),
            TagOperationState.Undoing => (ended with { State = isComplete ? TagOperationState.Undone : TagOperationState.UndoStopped }, rules),
            _ => null,
        };
    }

    /// <summary>
    /// Applies the operation to one item.
    /// </summary>
    /// <param name="metadata">The item's metadata.</param>
    /// <returns>Whether anything stored changed.</returns>
    public bool Change(ItemMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        return Target is { } target ? metadata.ReplaceTags(Sources, target, OtherForm) : metadata.DeleteTags(Sources);
    }
}
