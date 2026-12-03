using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediatR;

namespace MediaFileClassifier.UseCases.Review.ReviewItems;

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
