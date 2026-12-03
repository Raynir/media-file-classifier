using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediatR;

namespace MediaFileClassifier.UseCases.Review.ReviewItems;

/// <summary>
/// A review action that changes the item's AI results (D021). Edit is a save from the editor: <see cref="EditMetadataCommand"/>
/// with <see cref="ReviewOutcome.Edited"/>. Skip changes nothing, so it needs no command.
/// </summary>
public enum ReviewAction
{
    /// <summary>
    /// Accept: every effective AI value and tag is confirmed (origin Accepted, referencing its run), and the item becomes
    /// Reviewed (Accepted).
    /// </summary>
    Accept,

    /// <summary>
    /// Reject: every active AI run is marked rejected, so its AI text and tags stop being effective; user values and the
    /// embedding stay. The item becomes Reviewed (Rejected).
    /// </summary>
    Reject,
}

/// <summary>
/// Applies Accept or Reject to items (E08-S03-T01, T02) through <see cref="EditMetadataCommand"/>, so each item's
/// metadata, keyword index row and review state are written in one transaction, and the views hear about it.
/// </summary>
/// <param name="ItemIds">The items. Items that don't exist are skipped.</param>
/// <param name="Action">The action.</param>
/// <param name="Progress">Receives the number of items handled so far.</param>
public sealed record ReviewItemsCommand(
    IReadOnlyCollection<Id<MediaItem>> ItemIds,
    ReviewAction Action,
    IProgress<int>? Progress = null)
    : IRequest<EditMetadataResult>;

/// <summary>
/// Handles <see cref="ReviewItemsCommand"/>.
/// </summary>
/// <param name="sender">Sends the metadata edit.</param>
public sealed class ReviewItemsCommandHandler(ISender sender) : IRequestHandler<ReviewItemsCommand, EditMetadataResult>
{
    /// <inheritdoc />
    public Task<EditMetadataResult> Handle(ReviewItemsCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var (edit, outcome) = request.Action switch
        {
            ReviewAction.Accept => ((MetadataEdit)new MetadataEdit.AcceptAiResults(), ReviewOutcome.Accepted),
            ReviewAction.Reject => (new MetadataEdit.RejectAiResults(), ReviewOutcome.Rejected),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Action, "Unknown review action."),
        };
        return sender.Send(new EditMetadataCommand(request.ItemIds, [edit], Progress: request.Progress, Review: outcome), cancellationToken);
    }
}
