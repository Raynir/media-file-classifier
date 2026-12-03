namespace MediaFileClassifier.Domain.Media;

/// <summary>
/// An item's review columns at a moment (D619): taken before a review action, so its undo can put them back
/// (E08-S03-T04).
/// </summary>
/// <param name="Status">The review status.</param>
/// <param name="Outcome">The review outcome, set exactly while the item is Reviewed.</param>
/// <param name="ChangedAt">The review date, or <see langword="null"/> if the item was never reviewed.</param>
public sealed record ReviewState(ReviewStatus Status, ReviewOutcome? Outcome, DateTimeOffset? ChangedAt);
