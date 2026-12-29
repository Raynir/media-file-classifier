using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Collections;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Pairs;
using MediatR;

namespace MediaFileClassifier.UseCases.Duplicates.Resolution;

/// <summary>
/// Reverts what a metadata merge did on the keeper (E12-S04-T06): the tags it added, the fields it set where the keeper
/// still holds the merged value, the favorite it added and the collections it added the keeper to. Edits made after the
/// merge stay.
/// </summary>
internal static class DuplicateMergeRevert
{
    /// <summary>
    /// Reverts the merge and publishes the change. It isn't cancellable: once started, every part is reverted.
    /// </summary>
    /// <param name="library">The open library.</param>
    /// <param name="publisher">Publishes <see cref="ItemsMetadataChanged"/> for the keeper.</param>
    /// <param name="keeperId">The keeper.</param>
    /// <param name="record">What the merge changed.</param>
    /// <param name="now">Current time.</param>
    /// <returns>What was reverted, or <see langword="null"/> when the keeper doesn't exist any more.</returns>
    public static async Task<MetadataMergeRevertOutcome?> RevertAsync(
        IOpenLibrary library,
        IPublisher publisher,
        Id<MediaItem> keeperId,
        MetadataMergeRecord record,
        DateTimeOffset now)
    {
        // The merge went to the picture that stands for a hidden RAW file (E03-S08-T06). When the pair changed since, the
        // values are on several files (MFC-675); each is reverted where it still holds them.
        MetadataMergeRevertOutcome? all = null;
        foreach (var itemId in await PairedItems.ToShownAsync(library, [keeperId, .. record.PairItems], CancellationToken.None).ConfigureAwait(false))
        {
            if (await RevertItemAsync(library, publisher, itemId, record, now).ConfigureAwait(false) is not { } outcome)
            {
                continue;
            }

            List<DescriptiveField> reverted = [.. (all?.RevertedFields ?? []).Union(outcome.RevertedFields)];
            all = new MetadataMergeRevertOutcome(
                [.. (all?.RemovedTags ?? []).Union(outcome.RemovedTags)],
                reverted,
                [.. (all?.KeptFields ?? []).Union(outcome.KeptFields).Except(reverted)])
            {
                RemovedCollections = [.. (all?.RemovedCollections ?? []).Union(outcome.RemovedCollections)],
                RemovedCustomFields = [.. (all?.RemovedCustomFields ?? []).Union(outcome.RemovedCustomFields)],
            };
        }

        return all;
    }

    private static async Task<MetadataMergeRevertOutcome?> RevertItemAsync(
        IOpenLibrary library,
        IPublisher publisher,
        Id<MediaItem> keeperId,
        MetadataMergeRecord record,
        DateTimeOffset now)
    {
        MetadataMergeRevertOutcome outcome;
        try
        {
            (_, outcome) = await library.Metadata.UpdateAsync(keeperId, MetadataOperation.UndoOf(MetadataOperationKind.DuplicateMerge), keeper => MetadataMergeRevert.Apply(keeper, record, now), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (KeyNotFoundException)
        {
            return null;
        }

        var change = (outcome.RevertedFields.Count > 0 ? ItemMetadataChange.Fields : 0) | (outcome.RemovedTags.Count > 0 ? ItemMetadataChange.Tags : 0)
            | (outcome.RemovedCustomFields.Count > 0 ? ItemMetadataChange.CustomFields : 0);
        if (change != 0)
        {
            await publisher.Publish(
                new ItemsMetadataChanged([keeperId], change) { Fields = outcome.RevertedFields.ToHashSet(), CustomFields = outcome.RemovedCustomFields.ToHashSet() },
                CancellationToken.None).ConfigureAwait(false);
        }

        if (record.FavoriteAdded
            && (await library.Items.SetFavoriteAsync([keeperId], false, now, CancellationToken.None).ConfigureAwait(false)).Count > 0)
        {
            await publisher.Publish(new ItemsMetadataChanged([keeperId], ItemMetadataChange.Favorite, false), CancellationToken.None).ConfigureAwait(false);
        }

        if (record.AddedCollections.Count > 0)
        {
            // Collections deleted since, or the keeper taken out by hand, are skipped.
            var removed = await library.Collections
                .RemoveMembershipsAsync([.. record.AddedCollections.Select(collectionId => new MembershipKey(collectionId, keeperId))], CancellationToken.None)
                .ConfigureAwait(false);
            if (removed.Count > 0)
            {
                List<Id<Collection>> collectionIds = [.. removed.Select(key => key.CollectionId)];
                outcome = outcome with { RemovedCollections = collectionIds };
                await publisher.Publish(new CollectionsChanged(CollectionChange.Memberships, collectionIds, [keeperId]), CancellationToken.None).ConfigureAwait(false);
            }
        }

        return outcome;
    }
}
