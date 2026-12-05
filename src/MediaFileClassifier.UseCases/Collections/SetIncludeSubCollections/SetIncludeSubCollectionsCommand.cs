using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.SetIncludeSubCollections;

/// <summary>
/// Sets whether opening a collection shows its sub-collections' items too (E11-S04), as the "Include sub-collections"
/// checkbox in its header does. The setting is stored with the collection.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="Include">Whether to include them.</param>
/// <returns>Whether the collection exists.</returns>
public sealed record SetIncludeSubCollectionsCommand(Id<Collection> CollectionId, bool Include) : IRequest<bool>;

/// <summary>
/// Handles <see cref="SetIncludeSubCollectionsCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class SetIncludeSubCollectionsCommandHandler(ILibrarySession session, IPublisher publisher) : IRequestHandler<SetIncludeSubCollectionsCommand, bool>
{
    /// <inheritdoc />
    public async Task<bool> Handle(SetIncludeSubCollectionsCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library
            || !await library.Collections.SetIncludeSubCollectionsAsync(request.CollectionId, request.Include, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await publisher.Publish(new CollectionsChanged(CollectionChange.Collections | CollectionChange.Memberships, [request.CollectionId], []), CancellationToken.None).ConfigureAwait(false);
        return true;
    }
}
