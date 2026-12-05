using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.GetCollectionPath;

/// <summary>
/// Gets the path to a collection (E11-S04): its top-level ancestor first, the collection itself last. For the tooltip
/// "Trips / Japan 2025 / Tokyo", or to expand a collection's ancestors when it's selected from elsewhere.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <returns>The path; empty when no library is open or the collection doesn't exist.</returns>
public sealed record GetCollectionPathQuery(Id<Collection> CollectionId) : IRequest<IReadOnlyList<Collection>>;

/// <summary>
/// Handles <see cref="GetCollectionPathQuery"/> for the open library.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetCollectionPathQueryHandler(ILibrarySession session) : IRequestHandler<GetCollectionPathQuery, IReadOnlyList<Collection>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<Collection>> Handle(GetCollectionPathQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return session.Current is { } library
            ? await library.Collections.GetPathAsync(request.CollectionId, cancellationToken).ConfigureAwait(false)
            : [];
    }
}
