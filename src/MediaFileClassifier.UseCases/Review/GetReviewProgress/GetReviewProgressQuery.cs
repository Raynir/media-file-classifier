using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediatR;

namespace MediaFileClassifier.UseCases.Review.GetReviewProgress;

/// <summary>
/// Gets the review progress of a scope (E08-S01-T04, D620): how many analysed items are reviewed and how many wait in
/// the queue. The Pending review entry's count and the Review page's progress bar both use it. Without an open
/// library the result is empty.
/// </summary>
/// <param name="Scope">The scope to count.</param>
public sealed record GetReviewProgressQuery(ReviewQueueScope Scope) : IRequest<ReviewProgress>;

/// <summary>
/// Handles <see cref="GetReviewProgressQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetReviewProgressQueryHandler(ILibrarySession session) : IRequestHandler<GetReviewProgressQuery, ReviewProgress>
{
    /// <inheritdoc />
    public async Task<ReviewProgress> Handle(GetReviewProgressQuery request, CancellationToken cancellationToken) =>
        session.Current is { } library
            ? await library.ReviewQueue.GetProgressAsync(request.Scope, cancellationToken).ConfigureAwait(false)
            : new ReviewProgress(0, 0);
}
