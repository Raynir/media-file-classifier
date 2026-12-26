using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Pairs;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.RemoveFromCollection;

/// <summary>
/// Removes one or more items from a collection (E11-S02-T01). Only the memberships go: the items stay in the library and
/// in their other collections. Items that aren't in it are skipped, so removing twice changes nothing.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="ItemIds">The items.</param>
/// <returns>The items removed; empty when no library is open or none was in the collection.</returns>
public sealed record RemoveFromCollectionCommand(Id<Collection> CollectionId, IReadOnlyList<Id<MediaItem>> ItemIds) : IRequest<IReadOnlyList<Id<MediaItem>>>;

/// <summary>
/// Handles <see cref="RemoveFromCollectionCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class RemoveFromCollectionCommandHandler(ILibrarySession session, IPublisher publisher)
    : IRequestHandler<RemoveFromCollectionCommand, IReadOnlyList<Id<MediaItem>>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<Id<MediaItem>>> Handle(RemoveFromCollectionCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library || request.ItemIds.Count == 0)
        {
            return [];
        }

        var shown = await PairedItems.ToShownAsync(library, request.ItemIds, cancellationToken).ConfigureAwait(false);
        var removed = await library.Collections
            .RemoveMembershipsAsync([.. shown.Select(itemId => new MembershipKey(request.CollectionId, itemId))], cancellationToken)
            .ConfigureAwait(false);
        List<Id<MediaItem>> itemIds = [.. removed.Select(membership => membership.ItemId)];
        if (itemIds.Count > 0)
        {
            await publisher.Publish(new CollectionsChanged(CollectionChange.Memberships, [request.CollectionId], itemIds), CancellationToken.None).ConfigureAwait(false);
        }

        return itemIds;
    }
}
