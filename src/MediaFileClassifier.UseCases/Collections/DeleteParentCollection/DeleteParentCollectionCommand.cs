using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.DeleteParentCollection;

/// <summary>
/// Deletes a collection that may have sub-collections (E11-S04-T04 backend): they move up one level, getting a numbered
/// name such as "Italy 2024 (2)" where theirs is taken, or they're deleted too. Items and their files are never touched:
/// they stay in the library and in their other collections. A collection without sub-collections is just deleted.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="SubCollections">What happens to its sub-collections.</param>
public sealed record DeleteParentCollectionCommand(Id<Collection> CollectionId, SubCollectionsOnDelete SubCollections = SubCollectionsOnDelete.MoveUp)
    : IRequest<CollectionDeleteResult>;

/// <summary>
/// Handles <see cref="DeleteParentCollectionCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class DeleteParentCollectionCommandHandler(ILibrarySession session, IPublisher publisher)
    : IRequestHandler<DeleteParentCollectionCommand, CollectionDeleteResult>
{
    /// <inheritdoc />
    public async Task<CollectionDeleteResult> Handle(DeleteParentCollectionCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return CollectionDeleteResult.NotFound;
        }

        var result = await library.Collections.DeleteAsync(request.CollectionId, request.SubCollections, cancellationToken).ConfigureAwait(false);
        if (result.Deleted)
        {
            await publisher.Publish(
                new CollectionsChanged(CollectionChange.Collections | CollectionChange.Memberships, [.. result.DeletedIds, .. result.MovedIds], []),
                CancellationToken.None).ConfigureAwait(false);
        }

        return result;
    }
}
