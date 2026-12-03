using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediatR;

namespace MediaFileClassifier.UseCases.Review.GetReviewQueuePage;

/// <summary>
/// Gets the next positions of the review queue after a cursor (E08-S02, D021): the item Single review shows next and
/// the few it prepares behind it.
/// </summary>
/// <param name="Scope">The scope.</param>
/// <param name="Order">The order.</param>
/// <param name="After">The position to continue after, or <see langword="null"/> for the start of the queue.</param>
/// <param name="Limit">The most positions to return.</param>
public sealed record GetReviewQueuePageQuery(ReviewQueueScope Scope, ReviewQueueOrder Order, ReviewQueuePosition? After, int Limit)
    : IRequest<IReadOnlyList<ReviewQueuePosition>>;

/// <summary>
/// Handles <see cref="GetReviewQueuePageQuery"/> for the open library.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetReviewQueuePageQueryHandler(ILibrarySession session)
    : IRequestHandler<GetReviewQueuePageQuery, IReadOnlyList<ReviewQueuePosition>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewQueuePosition>> Handle(GetReviewQueuePageQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return session.Current is { } library
            ? await library.ReviewQueue.GetPageAsync(request.Scope, request.Order, request.After, request.Limit, cancellationToken).ConfigureAwait(false)
            : [];
    }
}
