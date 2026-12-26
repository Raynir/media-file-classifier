using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Pairs;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.ReorderCollectionItems;

/// <summary>
/// Moves items within a collection's manual order (E11-S03-T02, D702): in front of another item, or to the end. The moved
/// items keep their order among themselves. A drop writes only the moved items, so it stays quick in a large collection.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="ItemIds">The items to move.</param>
/// <param name="Before">The item they go in front of, or <see langword="null"/> for the end.</param>
/// <returns>The collection's order before the move, to put back with <see cref="RestoreCollectionOrderCommand"/>, or
/// <see langword="null"/> when nothing moved, e.g. the items were in that place already.</returns>
public sealed record ReorderCollectionItemsCommand(Id<Collection> CollectionId, IReadOnlyList<Id<MediaItem>> ItemIds, Id<MediaItem>? Before)
    : IRequest<IReadOnlyList<Id<MediaItem>>?>;

/// <summary>
/// Handles <see cref="ReorderCollectionItemsCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class ReorderCollectionItemsCommandHandler(ILibrarySession session, IPublisher publisher)
    : IRequestHandler<ReorderCollectionItemsCommand, IReadOnlyList<Id<MediaItem>>?>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<Id<MediaItem>>?> Handle(ReorderCollectionItemsCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library || request.ItemIds.Count == 0)
        {
            return null;
        }

        var shown = await PairedItems.ToShownAsync(library, request.ItemIds, cancellationToken).ConfigureAwait(false);
        Id<MediaItem>? before = request.Before is { } next ? (await PairedItems.ToShownAsync(library, [next], cancellationToken).ConfigureAwait(false))[0] : null;
        var previous = await library.Collections
            .MoveInOrderAsync(request.CollectionId, shown, before, cancellationToken)
            .ConfigureAwait(false);
        if (previous is not null)
        {
            await publisher.Publish(new CollectionsChanged(CollectionChange.Memberships, [request.CollectionId], shown), CancellationToken.None).ConfigureAwait(false);
        }

        return previous;
    }
}

/// <summary>
/// Puts a collection's items back in an order, to undo a reorder.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="Order">The order the move returned.</param>
/// <returns><see langword="true"/> if the order changed.</returns>
public sealed record RestoreCollectionOrderCommand(Id<Collection> CollectionId, IReadOnlyList<Id<MediaItem>> Order) : IRequest<bool>;

/// <summary>
/// Handles <see cref="RestoreCollectionOrderCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class RestoreCollectionOrderCommandHandler(ILibrarySession session, IPublisher publisher)
    : IRequestHandler<RestoreCollectionOrderCommand, bool>
{
    /// <inheritdoc />
    public async Task<bool> Handle(RestoreCollectionOrderCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return false;
        }

        var changed = await library.Collections.SetOrderAsync(request.CollectionId, request.Order, cancellationToken).ConfigureAwait(false);
        if (changed)
        {
            await publisher.Publish(new CollectionsChanged(CollectionChange.Memberships, [request.CollectionId], []), CancellationToken.None).ConfigureAwait(false);
        }

        return changed;
    }
}
