using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Pairs;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.CreateCollection;

/// <summary>
/// Creates a collection (E11-S02-T01), optionally with items in it, as "New collection…" in "Add to collection" does,
/// or inside another collection, as "New sub-collection…" does (E11-S04). The name is trimmed, and must not be blank,
/// longer than <see cref="Collection.MaxNameLength"/> or used by a sibling, ignoring case.
/// </summary>
/// <param name="Name">The name.</param>
/// <param name="ItemIds">Items to add to it, in order; unknown items are skipped.</param>
/// <param name="ParentId">The collection to create it in, or <see langword="null"/> for a top-level one. Nothing is
/// created if it doesn't exist.</param>
public sealed record CreateCollectionCommand(string Name, IReadOnlyList<Id<MediaItem>>? ItemIds = null, Id<Collection>? ParentId = null)
    : IRequest<CreateCollectionResult>;

/// <summary>
/// The outcome of <see cref="CreateCollectionCommand"/>.
/// </summary>
/// <param name="CollectionId">The new collection, or <see langword="null"/> if none was created.</param>
/// <param name="Error">Why the name can't be used, or <see langword="null"/>. Neither is set when no library is open or
/// the parent doesn't exist.</param>
/// <param name="AddedItemIds">The items added to it.</param>
public sealed record CreateCollectionResult(Id<Collection>? CollectionId, CollectionNameError? Error, IReadOnlyList<Id<MediaItem>> AddedItemIds)
{
    /// <summary>
    /// Gets the result when no library is open.
    /// </summary>
    public static CreateCollectionResult NoLibrary { get; } = new(null, null, []);

    /// <summary>
    /// Gets the result when the parent collection doesn't exist (E11-S04), e.g. it was deleted in another window.
    /// </summary>
    public static CreateCollectionResult ParentNotFound { get; } = new(null, null, []);
}

/// <summary>
/// Handles <see cref="CreateCollectionCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="clock">The clock, for the creation time.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class CreateCollectionCommandHandler(ILibrarySession session, TimeProvider clock, IPublisher publisher)
    : IRequestHandler<CreateCollectionCommand, CreateCollectionResult>
{
    /// <inheritdoc />
    public async Task<CreateCollectionResult> Handle(CreateCollectionCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return CreateCollectionResult.NoLibrary;
        }

        if (Collection.CheckName(request.Name) is { } error)
        {
            return new CreateCollectionResult(null, error, []);
        }

        var now = clock.GetUtcNow();
        var collection = Collection.Create(request.Name, request.ParentId, now);
        try
        {
            if (!await library.Collections.AddAsync(collection, cancellationToken).ConfigureAwait(false))
            {
                return new CreateCollectionResult(null, CollectionNameError.Taken, []);
            }
        }
        catch (KeyNotFoundException)
        {
            return CreateCollectionResult.ParentNotFound;
        }

        // The collection exists now, so the items are added and the change published even if the caller gives up.
        List<Id<MediaItem>> added = [];
        if (request.ItemIds is { Count: > 0 } itemIds)
        {
            var shown = await PairedItems.ToShownAsync(library, itemIds, CancellationToken.None).ConfigureAwait(false);
            var memberships = await library.Collections
                .AddMembershipsAsync([.. shown.Select(itemId => new MembershipKey(collection.Id, itemId))], now, CancellationToken.None)
                .ConfigureAwait(false);
            added.AddRange(memberships.Select(membership => membership.ItemId));
        }

        var change = CollectionChange.Collections | (added.Count > 0 ? CollectionChange.Memberships : 0);
        await publisher.Publish(new CollectionsChanged(change, [collection.Id], added), CancellationToken.None).ConfigureAwait(false);
        return new CreateCollectionResult(collection.Id, null, added);
    }
}
