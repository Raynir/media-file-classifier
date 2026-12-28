using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Duplicates.MergeMetadata;
using MediaFileClassifier.UseCases.Sidecars;
using MediatR;

namespace MediaFileClassifier.UseCases.Pairs;

/// <summary>
/// Works off the queue of RAW files whose pair may have changed (E03-S08-T06). The picture of a pair holds the user's
/// metadata: what a RAW file has is merged into the picture before the RAW file is hidden, and the picture's is copied to
/// it before it is shown on its own again. Where both had a value, the picture's stays, as in a duplicate merge.
/// </summary>
/// <param name="publisher">Announces the metadata changes.</param>
/// <param name="clock">Clock.</param>
public sealed class ItemPairUpdater(IPublisher publisher, TimeProvider clock) : IDisposable
{
    /// <summary>
    /// The RAW files read and written at a time, the writer's batch size (D072).
    /// </summary>
    public const int BatchSize = 100;

    private readonly SemaphoreSlim running = new(1, 1);

    /// <summary>
    /// Updates the pairs of all queued RAW files.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="toAnalyze">Gets the items that are shown on their own again and need an analysis, batch by batch, so those
    /// of the batches written before a failure aren't forgotten.</param>
    /// <param name="cancellationToken">Cancellation token. Batches already written stay written.</param>
    /// <returns>The task.</returns>
    public async Task UpdateAsync(IOpenLibrary library, ICollection<Id<MediaItem>> toAnalyze, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(toAnalyze);

        await running.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var operation = new MetadataOperation(MetadataOperationKind.Pairing);
            while (await library.Pairs.GetQueuedAsync(BatchSize, cancellationToken).ConfigureAwait(false) is { Count: > 0 } queued)
            {
                List<ItemPairChange> changed = [.. queued.Where(change => change.IsChanged)];
                var lent = await GetLentAsync(library, changed, cancellationToken).ConfigureAwait(false);
                if (changed.Count > 0)
                {
                    await MoveMetadataAsync(library, changed, operation, cancellationToken).ConfigureAwait(false);
                }

                var written = await library.Pairs.ApplyAsync(queued, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                Id<MediaItem>[] needSidecar = [.. changed.Select(change => change.ItemId).Where(written.Contains)];
                if (needSidecar.Length > 0)
                {
                    // From now on they get the picture's values (DNEW-560), or their own again instead of them.
                    await publisher.Publish(new SidecarsNeeded(needSidecar) { Foreign = lent }, CancellationToken.None).ConfigureAwait(false);
                }

                List<Id<MediaItem>> shown = [.. changed.Where(change => change.NewMainId is null && written.Contains(change.ItemId)).Select(change => change.ItemId)];
                if (shown.Count > 0)
                {
                    foreach (var summary in await library.Items.GetSummariesByIdsAsync(shown, cancellationToken).ConfigureAwait(false))
                    {
                        if (summary.Status == MediaItemStatus.Pending
                            || (summary.Status == MediaItemStatus.Indexed && await HasLostVectorsAsync(library, summary.Id, cancellationToken).ConfigureAwait(false)))
                        {
                            toAnalyze.Add(summary.Id);
                        }
                    }
                }
            }
        }
        finally
        {
            running.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => running.Dispose();

    // What the sidecars of files that lose their picture have from it.
    private static async Task<Dictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>> GetLentAsync(IOpenLibrary library, List<ItemPairChange> changes, CancellationToken cancellationToken)
    {
        Id<MediaItem>[] pictures = [.. changes.Select(change => change.OldMainId).OfType<Id<MediaItem>>().Distinct()];
        if (pictures.Length == 0)
        {
            return [];
        }

        var metadata = await library.Metadata.GetManyAsync(pictures, cancellationToken).ConfigureAwait(false);
        return changes.Where(change => change.OldMainId is { } picture && metadata.ContainsKey(picture)).ToDictionary(
            change => change.ItemId,
            IReadOnlySet<MetadataKey> (change) => GetShownKeys(metadata[change.OldMainId!.Value]));
    }

    private static HashSet<MetadataKey> GetShownKeys(ItemMetadata metadata) =>
    [
        .. metadata.GetEffectiveTags().Select(tag => MetadataKey.Of(tag.Tag)),
        .. new[] { DescriptiveField.Title, DescriptiveField.Description }.Where(field => metadata.GetEffectiveValue(field) is not null).Select(MetadataKey.Of),
    ];

    private static bool IsEmpty(UserLayerSnapshot layer) =>
        layer.UserValues.Count == 0 && layer.UserTags.Count == 0 && layer.Rejections.Count == 0 && layer.CustomValues.Count == 0;

    // A switch to another search model deletes the old vectors, and a hidden file gets no new ones.
    private static async Task<bool> HasLostVectorsAsync(IOpenLibrary library, Id<MediaItem> itemId, CancellationToken cancellationToken) =>
        library.Library.Settings.ActiveSearchModelId is not null
        && (await library.Embeddings.GetAsync(itemId, cancellationToken).ConfigureAwait(false)).Count == 0;

    private async Task MoveMetadataAsync(IOpenLibrary library, List<ItemPairChange> changes, MetadataOperation operation, CancellationToken cancellationToken)
    {
        // Most files have no user metadata, so what there is gets read for the whole batch first.
        Id<MediaItem>[] ids =
        [
            .. changes.SelectMany(change => new[] { change.ItemId, change.OldMainId, change.NewMainId }).Where(id => id is not null).Select(id => id!.Value).Distinct(),
        ];
        var edited = (await library.Metadata.GetManyAsync(ids, cancellationToken).ConfigureAwait(false))
            .Where(item => !IsEmpty(item.Value.CaptureUserLayer()))
            .Select(item => item.Key)
            .ToHashSet();
        edited.UnionWith((await library.Items.GetSummariesByIdsAsync(ids, cancellationToken).ConfigureAwait(false)).Where(summary => summary.IsFavorite).Select(summary => summary.Id));
        edited.UnionWith((await library.Collections.GetMembershipsAsync(ids, cancellationToken).ConfigureAwait(false)).Select(membership => membership.ItemId));

        foreach (var change in changes)
        {
            if (change.OldMainId is { } oldMain && (edited.Contains(oldMain) || edited.Contains(change.ItemId)))
            {
                await CopyAsync(library, oldMain, change.ItemId, operation, cancellationToken).ConfigureAwait(false);
                edited.Add(change.ItemId);
            }

            if (change.NewMainId is { } newMain && edited.Contains(change.ItemId))
            {
                await MergeAsync(library, change.ItemId, newMain, operation, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // Gives an item exactly the user metadata of another. What it had itself was merged into the other when they were
    // paired, and may have been changed there since.
    private async Task CopyAsync(IOpenLibrary library, Id<MediaItem> from, Id<MediaItem> to, MetadataOperation operation, CancellationToken cancellationToken)
    {
        // The tags the user rejected stay rejected, on either file: a merge doesn't carry them.
        var rejected = (await library.Metadata.GetAsync(from, cancellationToken).ConfigureAwait(false)).CaptureUserLayer().Rejections;
        await library.Metadata.UpdateAsync(
            to,
            operation,
            item => item.RestoreUserLayer(new UserLayerSnapshot([], [], [.. item.CaptureUserLayer().Rejections, .. rejected.Select(rejection => rejection with { ItemId = to, RejectedFrom = null })], [])),
            cancellationToken).ConfigureAwait(false);
        await library.Items.SetFavoriteAsync([to], false, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);

        var memberships = await library.Collections.GetMembershipsAsync([from, to], cancellationToken).ConfigureAwait(false);
        var kept = memberships.Where(membership => membership.ItemId == from).Select(membership => membership.CollectionId).ToHashSet();
        List<MembershipKey> stale =
        [
            .. memberships.Where(membership => membership.ItemId == to && !kept.Contains(membership.CollectionId)).Select(membership => new MembershipKey(membership.CollectionId, to)),
        ];
        if (stale.Count > 0)
        {
            await library.Collections.RemoveMembershipsAsync(stale, cancellationToken).ConfigureAwait(false);
        }

        await MergeAsync(library, from, to, operation, cancellationToken).ConfigureAwait(false);

        // Also where it was a member already: the user may have moved the picture since.
        await library.Collections.SharePlaceAsync(kept, to, from, CancellationToken.None).ConfigureAwait(false);
    }

    // Where the other file joins a collection, it takes the place of the first one.
    private async Task MergeAsync(IOpenLibrary library, Id<MediaItem> from, Id<MediaItem> to, MetadataOperation operation, CancellationToken cancellationToken)
    {
        var result = await MergeMetadataCommandHandler.MergeAsync(library, publisher, new MergeMetadataCommand(to, [from]) { Operation = operation }, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await library.Collections.SharePlaceAsync(result.AddedCollections, to, from, CancellationToken.None).ConfigureAwait(false);
    }
}
