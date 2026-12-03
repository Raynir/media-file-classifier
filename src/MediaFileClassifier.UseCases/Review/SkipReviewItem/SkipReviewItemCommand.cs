using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using MediatR;

namespace MediaFileClassifier.UseCases.Review.SkipReviewItem;

/// <summary>
/// The review action Skip (D021): nothing changes and the item stays Unreviewed. It only goes on the review undo stack,
/// so Ctrl+Z steps back to the item (E08-S03-T04). It isn't written to the activity log, since nothing happened.
/// </summary>
/// <param name="ItemId">The item skipped.</param>
public sealed record SkipReviewItemCommand(Id<MediaItem> ItemId) : IRequest;

/// <summary>
/// Handles <see cref="SkipReviewItemCommand"/>.
/// </summary>
/// <param name="stack">The undo stack.</param>
public sealed class SkipReviewItemCommandHandler(ReviewUndoStack stack) : IRequestHandler<SkipReviewItemCommand>
{
    /// <inheritdoc />
    public Task Handle(SkipReviewItemCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        stack.Push(new ReviewUndoEntry(ReviewUndoAction.Skip, [request.ItemId]));
        return Task.CompletedTask;
    }
}
