using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Collections;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediatR;

namespace MediaFileClassifier.UseCases.Duplicates.MergeMetadata;

/// <summary>
/// Merges the user's metadata of duplicates into the item kept (E12-S04-T02, spec 1.8), before the duplicates are removed
/// from the library: user tags are combined, the keeper becomes a favorite if any member was one, and user field values
/// follow <see cref="MetadataMerge"/> (the keeper's value wins, a field only members have is copied, other values are
/// reported as conflicts). AI values are not merged. The members are not changed. The keeper joins every collection a
/// member is in (E11-S02-T06); the members keep their memberships.
/// </summary>
/// <param name="KeeperId">The item kept.</param>
/// <param name="MemberIds">The other members, in order of preference. The keeper and unknown items are ignored.</param>
/// <param name="Choices">The value the user picked per conflicting field (E12-S04 resolve dialog); none keeps the keeper's values.</param>
public sealed record MergeMetadataCommand(
    Id<MediaItem> KeeperId,
    IReadOnlyList<Id<MediaItem>> MemberIds,
    IReadOnlyDictionary<DescriptiveField, FieldValue>? Choices = null) : IRequest<MergeMetadataResult>
{
    /// <summary>
    /// Gets the operation the merge belongs to, for the edit history (E07-S07).
    /// </summary>
    public MetadataOperation Operation { get; init; } = new(MetadataOperationKind.DuplicateMerge);
}

/// <summary>
/// The outcome of <see cref="MergeMetadataCommand"/>.
/// </summary>
/// <param name="Outcome">What changed in the keeper's metadata, and the conflicts.</param>
/// <param name="FavoriteAdded">Whether the keeper became a favorite.</param>
/// <param name="TooManyTags">Whether the keeper now has more user tags than <see cref="MetadataLimits.UserTagsPerItem"/>.
/// The merge keeps them all; adding another tag to the keeper is refused until some are removed.</param>
/// <param name="Undo">What the keeper had before, to put back (E12-S04-T06), or <see langword="null"/> if nothing changed.</param>
public sealed record MergeMetadataResult(MetadataMergeOutcome Outcome, bool FavoriteAdded, bool TooManyTags, MetadataMergeUndo? Undo)
{
    /// <summary>
    /// Gets the result of a merge that changed nothing: no library, no keeper or no member.
    /// </summary>
    public static MergeMetadataResult None { get; } = new(new MetadataMergeOutcome([], [], []), false, false, null);

    /// <summary>
    /// Gets exactly what the merge changed on the keeper, so an undo reverts only that (E12-S04-T06), or
    /// <see langword="null"/> if nothing changed.
    /// </summary>
    public MetadataMergeRecord? Record { get; init; }

    /// <summary>
    /// Gets the collections the keeper was added to because a member was in them (E11-S02-T06).
    /// </summary>
    public IReadOnlyList<Id<Collection>> AddedCollections { get; init; } = [];
}

/// <summary>
/// What the keeper of a metadata merge had before it, so the merge can be undone: its user layer (put back with
/// <see cref="ItemMetadata.RestoreUserLayer"/>) and its favorite mark.
/// </summary>
/// <param name="KeeperId">The keeper.</param>
/// <param name="UserLayer">The keeper's user layer before the merge.</param>
/// <param name="WasFavorite">Whether the keeper was a favorite before the merge.</param>
public sealed record MetadataMergeUndo(Id<MediaItem> KeeperId, UserLayerSnapshot UserLayer, bool WasFavorite)
{
    /// <summary>
    /// Gets the collections the merge added the keeper to; undo takes it out of them.
    /// </summary>
    public IReadOnlyList<Id<Collection>> AddedCollections { get; init; } = [];
}

/// <summary>
/// Handles <see cref="MergeMetadataCommand"/> for the open library and publishes <see cref="ItemsMetadataChanged"/> for the
/// keeper.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="clock">The clock, for the change time.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class MergeMetadataCommandHandler(ILibrarySession session, TimeProvider clock, IPublisher publisher)
    : IRequestHandler<MergeMetadataCommand, MergeMetadataResult>
{
    /// <inheritdoc />
    public async Task<MergeMetadataResult> Handle(MergeMetadataCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library)
        {
            return MergeMetadataResult.None;
        }

        // A RAW file's metadata is on the picture of its pair (E03-S08-T06): that is where a merge into the RAW file goes,
        // and a hidden RAW file has nothing of its own to give.
        var mains = await library.Pairs.GetMainItemsAsync([request.KeeperId, .. request.MemberIds], cancellationToken).ConfigureAwait(false);
        var keeperId = mains.GetValueOrDefault(request.KeeperId, request.KeeperId);
        var hidden = await library.Pairs.GetPairsAsync([keeperId], cancellationToken).ConfigureAwait(false);
        var result = await MergeAsync(
            library,
            publisher,
            request with
            {
                KeeperId = keeperId,
                MemberIds = [.. request.MemberIds.Where(id => !mains.ContainsKey(id))],
            },
            clock.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        return hidden.Count == 0 || result.Record is null
            ? result
            : result with { Record = result.Record with { PairItems = [keeperId, .. hidden.Select(pair => pair.ItemId)] } };
    }

    /// <summary>
    /// Merges the members' user metadata into the keeper of a library that may no longer be the open one.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="publisher">Announces the changes.</param>
    /// <param name="request">The keeper and the members, taken as they are, hidden or not.</param>
    /// <param name="now">The current time.</param>
    /// <param name="cancellationToken">Cancellation token, until the first write.</param>
    /// <returns>What was merged.</returns>
    internal static async Task<MergeMetadataResult> MergeAsync(
        IOpenLibrary library,
        IPublisher publisher,
        MergeMetadataCommand request,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var memberIds = request.MemberIds.Where(id => id != request.KeeperId).Distinct().ToList();
        if (memberIds.Count == 0)
        {
            return MergeMetadataResult.None;
        }

        var summaries = (await library.Items.GetSummariesByIdsAsync([request.KeeperId, .. memberIds], cancellationToken).ConfigureAwait(false))
            .ToDictionary(summary => summary.Id);
        memberIds.RemoveAll(id => !summaries.ContainsKey(id));
        if (!summaries.TryGetValue(request.KeeperId, out var keeper) || memberIds.Count == 0)
        {
            return MergeMetadataResult.None;
        }

        var loaded = await library.Metadata.GetManyAsync(memberIds, cancellationToken).ConfigureAwait(false);
        var members = memberIds.Select(id => loaded[id]).ToList();

        UserLayerSnapshot? before = null;
        var (metadata, outcome) = await library.Metadata.UpdateAsync(
            request.KeeperId,
            request.Operation,
            keeperMetadata =>
            {
                before = keeperMetadata.CaptureUserLayer();
                return MetadataMerge.Apply(keeperMetadata, members, request.Choices, now);
            },
            cancellationToken).ConfigureAwait(false);

        // Not cancellable from here on: the metadata is written, so the caller must get its undo snapshot.
        var favoriteAdded = false;
        if (!keeper.IsFavorite && memberIds.Any(id => summaries[id].IsFavorite))
        {
            var changed = await library.Items.SetFavoriteAsync([request.KeeperId], true, now, CancellationToken.None).ConfigureAwait(false);
            favoriteAdded = changed.Count > 0;
        }

        var addedCollections = await MergeCollectionsAsync(library, request.KeeperId, memberIds, now).ConfigureAwait(false);
        await PublishAsync(publisher, request.KeeperId, outcome, favoriteAdded).ConfigureAwait(false);
        if (addedCollections.Count > 0)
        {
            await publisher.Publish(new CollectionsChanged(CollectionChange.Memberships, addedCollections, [request.KeeperId]), CancellationToken.None)
                .ConfigureAwait(false);
        }

        var userTags = metadata.Tags.Where(tag => tag.Source == MetadataSource.User).Select(tag => tag.Tag).Distinct().Count();
        var undo = outcome.Changed || favoriteAdded || addedCollections.Count > 0
            ? new MetadataMergeUndo(request.KeeperId, before!, keeper.IsFavorite) { AddedCollections = addedCollections }
            : null;
        var record = MetadataMergeRecord.From(before!, metadata, outcome, favoriteAdded) with { AddedCollections = addedCollections };
        return new MergeMetadataResult(outcome, favoriteAdded, userTags > MetadataLimits.UserTagsPerItem, undo)
        {
            Record = record.IsEmpty ? null : record,
            AddedCollections = addedCollections,
        };
    }

    /// <summary>
    /// Adds the keeper to every collection a member is in and it isn't (E11-S02-T06), members in order of preference.
    /// Not cancellable: the metadata is written already.
    /// </summary>
    private static async Task<IReadOnlyList<Id<Collection>>> MergeCollectionsAsync(
        IOpenLibrary library,
        Id<MediaItem> keeperId,
        IReadOnlyList<Id<MediaItem>> memberIds,
        DateTimeOffset now)
    {
        var memberships = await library.Collections.GetMembershipsAsync([keeperId, .. memberIds], CancellationToken.None).ConfigureAwait(false);
        var keeperHas = memberships.Where(membership => membership.ItemId == keeperId).Select(membership => membership.CollectionId).ToHashSet();
        var rank = memberIds.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        List<MembershipKey> wanted =
        [
            .. memberships
                .Where(membership => membership.ItemId != keeperId && !keeperHas.Contains(membership.CollectionId))
                .OrderBy(membership => rank[membership.ItemId]).ThenBy(membership => membership.AddedAt)
                .Select(membership => new MembershipKey(membership.CollectionId, keeperId))
                .Distinct(),
        ];
        if (wanted.Count == 0)
        {
            return [];
        }

        var added = await library.Collections.AddMembershipsAsync(wanted, now, CancellationToken.None).ConfigureAwait(false);
        return [.. added.Select(membership => membership.CollectionId)];
    }

    private static async Task PublishAsync(IPublisher publisher, Id<MediaItem> keeperId, MetadataMergeOutcome outcome, bool favoriteAdded)
    {
        HashSet<DescriptiveField> fields = [.. outcome.CopiedFields, .. outcome.ChosenFields];
        var change = (fields.Count > 0 ? ItemMetadataChange.Fields : 0) | (outcome.AddedTags.Count > 0 ? ItemMetadataChange.Tags : 0)
            | (outcome.CopiedCustomFields.Count > 0 ? ItemMetadataChange.CustomFields : 0);
        if (change != 0)
        {
            await publisher.Publish(
                new ItemsMetadataChanged([keeperId], change) { Fields = fields, CustomFields = outcome.CopiedCustomFields.Select(value => value.FieldId).ToHashSet() },
                CancellationToken.None).ConfigureAwait(false);
        }

        if (favoriteAdded)
        {
            await publisher.Publish(new ItemsMetadataChanged([keeperId], ItemMetadataChange.Favorite, true), CancellationToken.None).ConfigureAwait(false);
        }
    }
}
