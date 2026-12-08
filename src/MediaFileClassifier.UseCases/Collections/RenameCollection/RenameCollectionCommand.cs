using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.RenameCollection;

/// <summary>
/// Renames a collection (E11-S02-T01). The name follows the rules of creating one; changing only its case is allowed.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="Name">The new name.</param>
public sealed record RenameCollectionCommand(Id<Collection> CollectionId, string Name) : IRequest<RenameCollectionResult>;

/// <summary>
/// The outcome of <see cref="RenameCollectionCommand"/>.
/// </summary>
/// <param name="Renamed">Whether the collection has the new name now.</param>
/// <param name="Error">Why the name can't be used, or <see langword="null"/>. Neither is set when no library is open or the
/// collection doesn't exist.</param>
public sealed record RenameCollectionResult(bool Renamed, CollectionNameError? Error)
{
    /// <summary>
    /// Gets the result when no library is open or the collection doesn't exist.
    /// </summary>
    public static RenameCollectionResult NotFound { get; } = new(false, null);
}

/// <summary>
/// Handles <see cref="RenameCollectionCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class RenameCollectionCommandHandler(ILibrarySession session, IPublisher publisher)
    : IRequestHandler<RenameCollectionCommand, RenameCollectionResult>
{
    /// <inheritdoc />
    public async Task<RenameCollectionResult> Handle(RenameCollectionCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return RenameCollectionResult.NotFound;
        }

        if (Collection.CheckName(request.Name) is { } error)
        {
            return new RenameCollectionResult(false, error);
        }

        switch (await library.Collections.RenameAsync(request.CollectionId, request.Name, cancellationToken).ConfigureAwait(false))
        {
            case CollectionRenameOutcome.NameTaken:
                return new RenameCollectionResult(false, CollectionNameError.Taken);
            case CollectionRenameOutcome.NotFound:
                return RenameCollectionResult.NotFound;
            default:
                await publisher.Publish(new CollectionsChanged(CollectionChange.Collections, [request.CollectionId], []), CancellationToken.None).ConfigureAwait(false);
                return new RenameCollectionResult(true, null);
        }
    }
}
