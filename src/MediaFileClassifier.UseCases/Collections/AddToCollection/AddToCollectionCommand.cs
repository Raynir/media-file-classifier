using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Pairs;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.AddToCollection;

/// <summary>
/// Adds one or more items to a collection (E11-S02-T01), at the end of its manual order in the order given: "Add to
/// collection" in the context menu, a drop on the collection in the navigation panel, or the details panel. Items
/// already in it, and unknown items, are skipped, so adding twice changes nothing.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="ItemIds">The items.</param>
/// <returns>The items added; empty when no library is open, the collection doesn't exist or every item was in it.</returns>
public sealed record AddToCollectionCommand(Id<Collection> CollectionId, IReadOnlyList<Id<MediaItem>> ItemIds) : IRequest<IReadOnlyList<Id<MediaItem>>>;

/// <summary>
/// Handles <see cref="AddToCollectionCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="clock">The clock, for the time added.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class AddToCollectionCommandHandler(ILibrarySession session, TimeProvider clock, IPublisher publisher)
    : IRequestHandler<AddToCollectionCommand, IReadOnlyList<Id<MediaItem>>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<Id<MediaItem>>> Handle(AddToCollectionCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library || request.ItemIds.Count == 0)
        {
            return [];
        }

        var shown = await PairedItems.ToShownAsync(library, request.ItemIds, cancellationToken).ConfigureAwait(false);
        var added = await library.Collections
            .AddMembershipsAsync([.. shown.Select(itemId => new MembershipKey(request.CollectionId, itemId))], clock.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
        List<Id<MediaItem>> itemIds = [.. added.Select(membership => membership.ItemId)];
        if (itemIds.Count > 0)
        {
            await publisher.Publish(new CollectionsChanged(CollectionChange.Memberships, [request.CollectionId], itemIds), CancellationToken.None).ConfigureAwait(false);
        }

        return itemIds;
    }
}
