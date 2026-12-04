using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.DeleteCollection;

/// <summary>
/// Deletes a collection and its memberships (E11-S02-T01). Its items and their files are never touched: they stay in
/// the library and in their other collections.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <returns>Whether the collection existed and was deleted.</returns>
public sealed record DeleteCollectionCommand(Id<Collection> CollectionId) : IRequest<bool>;

/// <summary>
/// Handles <see cref="DeleteCollectionCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class DeleteCollectionCommandHandler(ILibrarySession session, IPublisher publisher) : IRequestHandler<DeleteCollectionCommand, bool>
{
    /// <inheritdoc />
    public async Task<bool> Handle(DeleteCollectionCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library
            || !await library.Collections.DeleteAsync(request.CollectionId, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await publisher.Publish(
            new CollectionsChanged(CollectionChange.Collections | CollectionChange.Memberships, [request.CollectionId], []),
            CancellationToken.None).ConfigureAwait(false);
        return true;
    }
}
