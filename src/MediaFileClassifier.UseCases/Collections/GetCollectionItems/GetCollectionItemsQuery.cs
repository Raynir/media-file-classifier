using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Collections.GetCollectionTree;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.GetCollectionItems;

/// <summary>
/// Gets the items of a collection in its manual order, optionally with its sub-collections' items (E11-S04): first its
/// own items by position, then each descendant's, depth-first with siblings in name order, by their positions. Each item
/// shows once, through the first collection that has it, which "Remove from…" names. Item status isn't looked at:
/// Excluded items are left out where the items are shown.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="IncludeSubCollections">Whether to include its sub-collections' items, or <see langword="null"/> to use the
/// collection's own setting.</param>
/// <returns>The memberships the items show through; empty when no library is open or the collection doesn't exist.</returns>
public sealed record GetCollectionItemsQuery(Id<Collection> CollectionId, bool? IncludeSubCollections = null) : IRequest<IReadOnlyList<CollectionMembership>>;

/// <summary>
/// Handles <see cref="GetCollectionItemsQuery"/> for the open library.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetCollectionItemsQueryHandler(ILibrarySession session) : IRequestHandler<GetCollectionItemsQuery, IReadOnlyList<CollectionMembership>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CollectionMembership>> Handle(GetCollectionItemsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return [];
        }

        var collections = await library.Collections.GetAllAsync(cancellationToken).ConfigureAwait(false);
        if (CollectionTree.Find(CollectionTree.Build(collections, new Dictionary<Id<Collection>, int>()), request.CollectionId) is not { } node)
        {
            return [];
        }

        var include = request.IncludeSubCollections ?? node.Collection.IncludeSubCollections;
        var memberships = await library.Collections.GetMembershipsAsync(request.CollectionId, include, cancellationToken).ConfigureAwait(false);
        var byCollection = memberships.ToLookup(membership => membership.CollectionId);
        HashSet<Id<MediaItem>> shown = [];
        List<CollectionMembership> ordered = [];
        foreach (var collection in include ? CollectionTree.Flatten(node) : [node])
        {
            ordered.AddRange(byCollection[collection.Collection.Id]
                .OrderBy(membership => membership.Position)
                .ThenBy(membership => membership.AddedAt)
                .Where(membership => shown.Add(membership.ItemId)));
        }

        return ordered;
    }
}
