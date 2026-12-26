using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.UseCases.Exclusions;

/// <summary>
/// A selection of items with the RAW files hidden behind them (E03-S08-T06). Removing, restoring and forgetting treat a
/// pair as one item, and count it once.
/// </summary>
internal sealed class PairExpansion
{
    private readonly HashSet<Id<MediaItem>> added;

    private PairExpansion(IReadOnlyList<Id<MediaItem>> itemIds, HashSet<Id<MediaItem>> added)
    {
        ItemIds = itemIds;
        this.added = added;
    }

    /// <summary>
    /// Gets the hidden items of the selection, then the selection itself.
    /// </summary>
    public IReadOnlyList<Id<MediaItem>> ItemIds { get; }

    /// <summary>
    /// Adds the hidden items to a selection.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="itemIds">The selected items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="keepHidden">Whether to leave the hidden items out.</param>
    /// <returns>The selection with its hidden items.</returns>
    public static async Task<PairExpansion> CreateAsync(IOpenLibrary library, IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken, bool keepHidden = false)
    {
        if (keepHidden)
        {
            return new PairExpansion([.. itemIds], []);
        }

        var pairs = await library.Pairs.GetPairsAsync(itemIds, cancellationToken).ConfigureAwait(false);
        var added = pairs.Select(pair => pair.ItemId).ToHashSet();
        added.ExceptWith(itemIds);
        return new PairExpansion([.. added, .. itemIds], added);
    }

    /// <summary>
    /// Counts the items the user sees: those they selected, without the hidden ones that came along.
    /// </summary>
    /// <param name="itemIds">Items of the expanded selection.</param>
    /// <returns>The number of items.</returns>
    public int CountShown(IReadOnlyCollection<Id<MediaItem>> itemIds) => itemIds.Count(id => !added.Contains(id));
}
