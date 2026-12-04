using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.GetItemCollections;

/// <summary>
/// Gets the collections that one or more items belong to (E11-S02-T01), for the details panel. With several items, each
/// collection tells how many of them it holds, so a check box can show all, some or none.
/// </summary>
/// <param name="ItemIds">The items.</param>
/// <returns>The collections holding at least one of the items, in name order; empty when no library is open.</returns>
public sealed record GetItemCollectionsQuery(IReadOnlyCollection<Id<MediaItem>> ItemIds) : IRequest<IReadOnlyList<ItemCollection>>;

/// <summary>
/// A collection that holds some of the items asked about.
/// </summary>
/// <param name="Collection">The collection.</param>
/// <param name="MemberCount">How many of the items it holds.</param>
public sealed record ItemCollection(CollectionSummary Collection, int MemberCount);

/// <summary>
/// Handles <see cref="GetItemCollectionsQuery"/> for the open library.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetItemCollectionsQueryHandler(ILibrarySession session) : IRequestHandler<GetItemCollectionsQuery, IReadOnlyList<ItemCollection>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ItemCollection>> Handle(GetItemCollectionsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library || request.ItemIds.Count == 0)
        {
            return [];
        }

        var memberships = await library.Collections.GetMembershipsAsync(request.ItemIds, cancellationToken).ConfigureAwait(false);
        if (memberships.Count == 0)
        {
            return [];
        }

        var counts = memberships.GroupBy(membership => membership.CollectionId).ToDictionary(group => group.Key, group => group.Count());
        var collections = await library.Collections.GetAllAsync(cancellationToken).ConfigureAwait(false);
        return [.. CollectionNames.Sort(collections.Where(collection => counts.ContainsKey(collection.Id)))
            .Select(collection => new ItemCollection(collection, counts[collection.Id]))];
    }
}
