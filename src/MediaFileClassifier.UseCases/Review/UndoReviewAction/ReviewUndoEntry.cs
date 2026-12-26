using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.UseCases.Review.UndoReviewAction;

/// <summary>
/// The five review actions (D021), as the undo stack names them (E08-S03-T04).
/// </summary>
public enum ReviewUndoAction
{
    /// <summary>Accept: the AI values were confirmed.</summary>
    Accept,

    /// <summary>Edit: a save from the editor in review mode.</summary>
    Edit,

    /// <summary>Skip: nothing changed; its undo steps back to the item.</summary>
    Skip,

    /// <summary>Re-analyze: an analysis was queued; its undo cancels what didn't run yet.</summary>
    Reanalyze,

    /// <summary>Reject: the active AI runs were rejected.</summary>
    Reject,
}

/// <summary>
/// One entry of the review undo stack (E08-S03-T04): an action on one item or, for a bulk action, on many, undone as one.
/// </summary>
/// <param name="Action">The action.</param>
/// <param name="ItemIds">The items it handled, in the order given.</param>
public sealed record ReviewUndoEntry(ReviewUndoAction Action, IReadOnlyList<Id<MediaItem>> ItemIds)
{
    /// <summary>
    /// Gets the re-analysis job of a Re-analyze, which its undo cancels.
    /// </summary>
    public Id<ProcessingJob>? JobId { get; init; }

    /// <summary>
    /// Gets what each item of an Accept, Edit or Reject looked like before it: its metadata layer and review state.
    /// </summary>
    internal IReadOnlyDictionary<Id<MediaItem>, ReviewItemSnapshot> Snapshots { get; init; } = new Dictionary<Id<MediaItem>, ReviewItemSnapshot>();

    /// <summary>
    /// Gets the user layers of pictures that got the values accepted on their hidden RAW files (MFC-675), before that.
    /// </summary>
    internal IReadOnlyDictionary<Id<MediaItem>, UserLayerSnapshot> Pictures { get; init; } = new Dictionary<Id<MediaItem>, UserLayerSnapshot>();

    /// <summary>
    /// Gets the pairs of the items at the time, or <see langword="null"/> when an earlier try of the undo has set back the
    /// other files.
    /// </summary>
    internal IReadOnlyCollection<ItemPair>? Hidden { get; init; } = [];
}

/// <summary>
/// One item before a review action.
/// </summary>
/// <param name="Metadata">The user's layer and the rejection of the active runs.</param>
/// <param name="Review">The review columns.</param>
internal sealed record ReviewItemSnapshot(ReviewLayerSnapshot Metadata, ReviewState Review);
