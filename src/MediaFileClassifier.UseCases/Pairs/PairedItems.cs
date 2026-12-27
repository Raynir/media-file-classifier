using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.UseCases.Pairs;

/// <summary>
/// The shared rule for writing user metadata by item ID (MFC-675): what is meant for a RAW file hidden behind its picture
/// goes to the picture, where the user sees it. An ID can be of a hidden file because a view read it before the pair was made.
/// </summary>
internal static class PairedItems
{
    /// <summary>
    /// Replaces hidden items by their pictures.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="itemIds">The items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items the user sees, each once, in the order given.</returns>
    public static async Task<IReadOnlyList<Id<MediaItem>>> ToShownAsync(IOpenLibrary library, IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken)
    {
        var mains = await library.Pairs.GetMainItemsAsync(itemIds, cancellationToken).ConfigureAwait(false);
        return [.. itemIds.Select(id => mains.GetValueOrDefault(id, id)).Distinct()];
    }

    /// <summary>
    /// Finds the other items an undo must set back, because a pair changed since the operation and its values went along: the
    /// picture an item is now hidden behind, and a RAW file that was hidden behind an item and is now shown on its own.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="before">What each changed item looked like before the operation.</param>
    /// <param name="hidden">The pairs of the changed items at the time of the operation, or <see langword="null"/> when an
    /// earlier try of the undo has set back the other items.</param>
    /// <returns>The other items, with the layer each gets.</returns>
    public static async Task<IReadOnlyDictionary<Id<MediaItem>, UserLayerSnapshot>> FindFollowersAsync(
        IOpenLibrary library,
        IReadOnlyDictionary<Id<MediaItem>, UserLayerSnapshot> before,
        IReadOnlyCollection<ItemPair>? hidden)
    {
        if (hidden is null)
        {
            return new Dictionary<Id<MediaItem>, UserLayerSnapshot>();
        }

        // A file that was hidden already had its values on the picture, so what it had itself says nothing about the others.
        var wasHidden = hidden.Select(pair => pair.ItemId).ToHashSet();
        List<(Id<MediaItem> Item, Id<MediaItem> Changed)> holders = [.. before.Keys.Where(id => !wasHidden.Contains(id)).Select(id => (id, id)), .. hidden.Select(pair => (pair.ItemId, pair.MainItemId))];
        var mains = await library.Pairs.GetMainItemsAsync([.. holders.Select(holder => holder.Item)], CancellationToken.None).ConfigureAwait(false);
        var followers = new Dictionary<Id<MediaItem>, UserLayerSnapshot>();
        foreach (var (item, changed) in holders)
        {
            var shown = mains.GetValueOrDefault(item, item);
            if (!before.ContainsKey(shown) && before.TryGetValue(changed, out var layer))
            {
                followers[shown] = followers.TryGetValue(shown, out var other) ? other.FilledFrom(layer) : layer;
            }
        }

        return followers;
    }

    /// <summary>
    /// Sets items back to the layers <see cref="FindFollowersAsync"/> found.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="layers">The layer of each item.</param>
    /// <param name="operation">The undo this belongs to, for the edit history.</param>
    /// <param name="written">Receives the items written, batch by batch.</param>
    /// <returns>The task.</returns>
    public static Task RestoreAsync(IOpenLibrary library, IReadOnlyDictionary<Id<MediaItem>, UserLayerSnapshot> layers, MetadataOperation operation, Action<IReadOnlyList<Id<MediaItem>>> written) =>
        layers.Count == 0
            ? Task.CompletedTask
            : library.Metadata.UpdateManyAsync(
                [.. layers.Keys],
                operation,
                metadata =>
                {
                    metadata.RestoreUserLayer(layers[metadata.ItemId].For(metadata));
                    return true;
                },
                written,
                CancellationToken.None);
}
