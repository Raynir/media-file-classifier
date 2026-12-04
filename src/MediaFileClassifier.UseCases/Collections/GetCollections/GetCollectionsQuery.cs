using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.GetCollections;

/// <summary>
/// The order of a collection list.
/// </summary>
public enum CollectionOrder
{
    /// <summary>By name, ignoring case, as in the navigation panel (spec 2.3).</summary>
    Name,

    /// <summary>Most recently used first: the last item added, or the creation if it's later. For the recent collections
    /// in "Add to collection".</summary>
    Recent,
}

/// <summary>
/// Lists the collections with their item counts (E11-S02-T01). The counts leave out Excluded items and include missing
/// ones.
/// </summary>
/// <param name="Order">The order.</param>
/// <param name="Limit">The most collections to return, e.g. a few recent ones; <see langword="null"/> for all.</param>
/// <returns>The collections; empty when no library is open.</returns>
public sealed record GetCollectionsQuery(CollectionOrder Order = CollectionOrder.Name, int? Limit = null) : IRequest<IReadOnlyList<CollectionSummary>>;

/// <summary>
/// Handles <see cref="GetCollectionsQuery"/> for the open library.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetCollectionsQueryHandler(ILibrarySession session) : IRequestHandler<GetCollectionsQuery, IReadOnlyList<CollectionSummary>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CollectionSummary>> Handle(GetCollectionsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Limit is { } limit)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(limit);
        }

        if (session.Current is not { } library)
        {
            return [];
        }

        var collections = await library.Collections.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var ordered = request.Order == CollectionOrder.Recent
            ? collections.OrderByDescending(collection => collection.LastUsedAt).ThenBy(collection => collection.Name, CollectionNames.Comparer)
            : CollectionNames.Sort(collections);
        return [.. request.Limit is { } most ? ordered.Take(most) : ordered];
    }
}
