using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.GetCollectionCovers;

/// <summary>
/// Works out what each collection shows as its cover (E11-S03-T03): its custom image, else its pinned item while that is
/// still in it, else its first item in manual order.
/// </summary>
/// <returns>The covers by collection; a collection with nothing to show isn't listed. Empty when no library is open.</returns>
public sealed record GetCollectionCoversQuery : IRequest<IReadOnlyDictionary<Id<Collection>, CollectionCover>>;

/// <summary>
/// Handles <see cref="GetCollectionCoversQuery"/> for the open library.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetCollectionCoversQueryHandler(ILibrarySession session)
    : IRequestHandler<GetCollectionCoversQuery, IReadOnlyDictionary<Id<Collection>, CollectionCover>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Id<Collection>, CollectionCover>> Handle(GetCollectionCoversQuery request, CancellationToken cancellationToken) =>
        session.Current is { } library
            ? await library.Collections.GetCoversAsync(cancellationToken).ConfigureAwait(false)
            : new Dictionary<Id<Collection>, CollectionCover>();
}
