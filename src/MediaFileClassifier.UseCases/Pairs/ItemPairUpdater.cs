using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Duplicates.MergeMetadata;
using MediatR;

namespace MediaFileClassifier.UseCases.Pairs;

/// <summary>
/// Works off the queue of RAW files whose pair may have changed (E03-S08-T06). The picture of a pair holds the user's
/// metadata: what a RAW file has is merged into the picture before the RAW file is hidden, and copied back before it is
/// shown on its own again, so no edit is lost either way.
/// </summary>
/// <param name="publisher">Announces the metadata changes.</param>
/// <param name="clock">Clock.</param>
public sealed class ItemPairUpdater(IPublisher publisher, TimeProvider clock) : IDisposable
{
    /// <summary>
    /// The RAW files read and written at a time, the writer's batch size (D072).
    /// </summary>
    public const int BatchSize = 100;

    private static readonly UserLayerSnapshot NoUserLayer = new([], [], [], []);

    private readonly SemaphoreSlim running = new(1, 1);

    /// <summary>
    /// Updates the pairs of all queued RAW files.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="cancellationToken">Cancellation token. Batches already written stay written.</param>
    /// <returns>The items that are shown on their own again and were never analyzed.</returns>
    public async Task<IReadOnlyList<Id<MediaItem>>> UpdateAsync(IOpenLibrary library, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);

        var toAnalyze = new List<Id<MediaItem>>();
        await running.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (await library.Pairs.GetQueuedAsync(BatchSize, cancellationToken).ConfigureAwait(false) is { Count: > 0 } queued)
            {
                List<ItemPairChange> changed = [.. queued.Where(change => change.IsChanged)];
                if (changed.Count > 0)
                {
                    await MoveMetadataAsync(library, changed, cancellationToken).ConfigureAwait(false);
                }

                var written = await library.Pairs.ApplyAsync(queued, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                List<Id<MediaItem>> shown = [.. changed.Where(change => change.NewMainId is null && written.Contains(change.ItemId)).Select(change => change.ItemId)];
                if (shown.Count > 0)
                {
                    toAnalyze.AddRange((await library.Items.GetSummariesByIdsAsync(shown, cancellationToken).ConfigureAwait(false))
                        .Where(summary => summary.Status == MediaItemStatus.Pending)
                        .Select(summary => summary.Id));
                }
            }
        }
        finally
        {
            running.Release();
        }

        return toAnalyze;
    }

    /// <inheritdoc />
    public void Dispose() => running.Dispose();

    private static bool IsEmpty(UserLayerSnapshot layer) =>
        layer.UserValues.Count == 0 && layer.UserTags.Count == 0 && layer.Rejections.Count == 0;

    private async Task MoveMetadataAsync(IOpenLibrary library, List<ItemPairChange> changes, CancellationToken cancellationToken)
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
                await CopyAsync(library, oldMain, change.ItemId, cancellationToken).ConfigureAwait(false);
                edited.Add(change.ItemId);
            }

            if (change.NewMainId is { } newMain && edited.Contains(change.ItemId))
            {
                await MergeAsync(library, change.ItemId, newMain, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // Gives an item exactly the user metadata of another. What it had itself was merged into the other when they were
    // paired, and may have been changed there since.
    private async Task CopyAsync(IOpenLibrary library, Id<MediaItem> from, Id<MediaItem> to, CancellationToken cancellationToken)
    {
        await library.Metadata.UpdateAsync(to, item => item.RestoreUserLayer(NoUserLayer), cancellationToken).ConfigureAwait(false);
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

        await MergeAsync(library, from, to, cancellationToken).ConfigureAwait(false);
    }

    private Task MergeAsync(IOpenLibrary library, Id<MediaItem> from, Id<MediaItem> to, CancellationToken cancellationToken) =>
        MergeMetadataCommandHandler.MergeAsync(library, publisher, new MergeMetadataCommand(to, [from]), clock.GetUtcNow(), cancellationToken);
}
