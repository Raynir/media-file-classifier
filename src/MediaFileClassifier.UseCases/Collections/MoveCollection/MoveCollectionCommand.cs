using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.MoveCollection;

/// <summary>
/// Moves a collection into another one, or to the top level (E11-S04-T01), as dragging it in the tree or "Move to…"
/// does. A collection can't move into itself or one of its descendants, nor next to a collection with the same name,
/// ignoring case. Its items, cover and order don't change.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="ParentId">The new parent, or <see langword="null"/> for the top level.</param>
public sealed record MoveCollectionCommand(Id<Collection> CollectionId, Id<Collection>? ParentId) : IRequest<MoveCollectionResult>;

/// <summary>
/// The outcome of <see cref="MoveCollectionCommand"/>.
/// </summary>
/// <param name="Outcome">What happened.</param>
/// <param name="PreviousParentId">The parent it had before, to undo the move; <see langword="null"/> when it was top-level
/// or wasn't found.</param>
public sealed record MoveCollectionResult(CollectionMoveOutcome Outcome, Id<Collection>? PreviousParentId)
{
    /// <summary>
    /// Gets a value indicating whether the collection has a new parent now.
    /// </summary>
    public bool Moved => Outcome == CollectionMoveOutcome.Moved;
}

/// <summary>
/// Handles <see cref="MoveCollectionCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class MoveCollectionCommandHandler(ILibrarySession session, IPublisher publisher) : IRequestHandler<MoveCollectionCommand, MoveCollectionResult>
{
    /// <inheritdoc />
    public async Task<MoveCollectionResult> Handle(MoveCollectionCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library
            || await library.Collections.GetAsync(request.CollectionId, cancellationToken).ConfigureAwait(false) is not { } collection)
        {
            return new MoveCollectionResult(CollectionMoveOutcome.NotFound, null);
        }

        // The repository checks again in its transaction; the parent read here is only for undo.
        var outcome = await library.Collections.MoveAsync(request.CollectionId, request.ParentId, cancellationToken).ConfigureAwait(false);
        if (outcome == CollectionMoveOutcome.Moved)
        {
            await publisher.Publish(new CollectionsChanged(CollectionChange.Collections | CollectionChange.Memberships, [request.CollectionId], []), CancellationToken.None).ConfigureAwait(false);
        }

        return new MoveCollectionResult(outcome, outcome == CollectionMoveOutcome.NotFound ? null : collection.ParentId);
    }
}
