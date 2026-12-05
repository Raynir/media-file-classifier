using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.SetCollectionCover;

/// <summary>
/// Takes a collection back to its default cover, the first item (E11-S03-T03). A stored custom image is deleted.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <returns>Whether the collection exists.</returns>
public sealed record ResetCollectionCoverCommand(Id<Collection> CollectionId) : IRequest<bool>;

/// <summary>
/// Handles <see cref="ResetCollectionCoverCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class ResetCollectionCoverCommandHandler(ILibrarySession session, IPublisher publisher) : IRequestHandler<ResetCollectionCoverCommand, bool>
{
    /// <inheritdoc />
    public async Task<bool> Handle(ResetCollectionCoverCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library
            || !await library.Collections.ResetCoverAsync(request.CollectionId, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await publisher.Publish(new CollectionsChanged(CollectionChange.Collections, [request.CollectionId], []), CancellationToken.None).ConfigureAwait(false);
        return true;
    }
}
