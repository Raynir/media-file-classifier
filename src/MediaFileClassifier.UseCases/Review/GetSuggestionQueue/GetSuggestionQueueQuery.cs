using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediatR;

namespace MediaFileClassifier.UseCases.Review.GetSuggestionQueue;

/// <summary>
/// Lists the New suggestions queue (E08-S06-T04, DNEW-B6): every item with a pending suggestion or a staged run, newest
/// import first, and which of them have a staged run.
/// </summary>
public sealed record GetSuggestionQueueQuery : IRequest<SuggestionQueue>;

/// <summary>
/// The items of the New suggestions queue.
/// </summary>
/// <param name="Items">Every queued item, newest import first.</param>
/// <param name="StagedItems">The queued items with a staged run.</param>
public sealed record SuggestionQueue(IReadOnlyList<Id<MediaItem>> Items, IReadOnlyList<Id<MediaItem>> StagedItems)
{
    /// <summary>
    /// Gets an empty queue.
    /// </summary>
    public static SuggestionQueue Empty { get; } = new([], []);
}

/// <summary>
/// Handles <see cref="GetSuggestionQueueQuery"/>: pages through the review queue's suggestions scope.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetSuggestionQueueQueryHandler(ILibrarySession session) : IRequestHandler<GetSuggestionQueueQuery, SuggestionQueue>
{
    private const int PageSize = 1000;

    /// <inheritdoc />
    public async Task<SuggestionQueue> Handle(GetSuggestionQueueQuery request, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library)
        {
            return SuggestionQueue.Empty;
        }

        var items = await ReadAllAsync(library.ReviewQueue, ReviewQueueScope.WithSuggestions, cancellationToken).ConfigureAwait(false);
        var staged = await ReadAllAsync(library.ReviewQueue, ReviewQueueScope.Staged, cancellationToken).ConfigureAwait(false);
        return new SuggestionQueue(items, staged);
    }

    private static async Task<List<Id<MediaItem>>> ReadAllAsync(IReviewQueue queue, ReviewQueueScope scope, CancellationToken cancellationToken)
    {
        var items = new List<Id<MediaItem>>();
        ReviewQueuePosition? after = null;
        while (true)
        {
            var page = await queue.GetPageAsync(scope, ReviewQueueOrder.NewestImportFirst, after, PageSize, cancellationToken).ConfigureAwait(false);
            items.AddRange(page.Select(position => position.ItemId));
            if (page.Count < PageSize)
            {
                return items;
            }

            after = page[^1];
        }
    }
}
