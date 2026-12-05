using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.SetCollectionCover;

/// <summary>
/// Pins an item of a collection as its cover (E11-S03-T03). The cover stays when the order changes, and returns to the
/// default if the item leaves the collection. It replaces a custom image.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="ItemId">The item; it must be in the collection.</param>
/// <returns>Whether the cover was set.</returns>
public sealed record SetCollectionCoverItemCommand(Id<Collection> CollectionId, Id<MediaItem> ItemId) : IRequest<bool>;

/// <summary>
/// Handles <see cref="SetCollectionCoverItemCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class SetCollectionCoverItemCommandHandler(ILibrarySession session, IPublisher publisher) : IRequestHandler<SetCollectionCoverItemCommand, bool>
{
    /// <inheritdoc />
    public async Task<bool> Handle(SetCollectionCoverItemCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library
            || !await library.Collections.SetCoverItemAsync(request.CollectionId, request.ItemId, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await publisher.Publish(new CollectionsChanged(CollectionChange.Collections, [request.CollectionId], []), CancellationToken.None).ConfigureAwait(false);
        return true;
    }
}
