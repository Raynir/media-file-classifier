using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// Reorders the items of the open collection (E11-S03-T02, D702, D703): a drop in the grid, Move to start and Move to end,
/// and the Alt+arrow keys that move the selection one place. They work only while the collection is shown in its manual
/// order and nothing narrows it. Every move is saved at once, and the toast's Undo (also Ctrl+Z) puts the order back.
/// </summary>
/// <param name="results">The browser's results, which know the open collection and its order.</param>
/// <param name="membership">Moves the items and tells the user.</param>
/// <param name="localizer">UI strings.</param>
public sealed class CollectionOrdering(SearchResultSource results, CollectionMembership membership, Localizer localizer)
{
    /// <summary>
    /// Gets a value indicating whether the items can be reordered now.
    /// </summary>
    public bool CanReorder => results.CanReorder && membership.OpenCollection() is not null;

    /// <summary>
    /// Gets the tip that tells why the items can't be dragged while the manual order is chosen but something narrows the
    /// list, or <see langword="null"/>.
    /// </summary>
    public string? BlockedHint => results.IsReorderBlocked ? localizer["Collections_ClearToReorder"] : null;

    /// <summary>
    /// Moves the selected items in front of another one: what a drop on the grid does.
    /// </summary>
    /// <param name="before">The item they go in front of, or <see langword="null"/> for the end.</param>
    /// <returns>A task that completes when they are moved.</returns>
    public async Task DropSelectionAsync(Id<MediaItem>? before)
    {
        if (CanReorder && membership.OpenCollection() is { } open)
        {
            await membership.ReorderAsync(open.Id, await membership.SelectedIdsAsync(), before);
        }
    }

    /// <summary>
    /// Moves the selected items to the start of the collection, keeping their order.
    /// </summary>
    /// <returns>A task that completes when they are moved.</returns>
    public async Task MoveToStartAsync()
    {
        if (await SelectionInOrderAsync() is { Selected.Count: > 0 } found)
        {
            await MoveAsync(found, found.All[0]);
        }
    }

    /// <summary>
    /// Moves the selected items to the end of the collection, keeping their order.
    /// </summary>
    /// <returns>A task that completes when they are moved.</returns>
    public async Task MoveToEndAsync()
    {
        if (await SelectionInOrderAsync() is { Selected.Count: > 0 } found)
        {
            await MoveAsync(found, before: null);
        }
    }

    /// <summary>
    /// Moves the selected items one place, as a block: they gather at the place the first (or last) of them is moving to.
    /// </summary>
    /// <param name="delta">-1 for one place earlier, 1 for one place later.</param>
    /// <returns>A task that completes when they are moved.</returns>
    public async Task NudgeAsync(int delta)
    {
        if (await SelectionInOrderAsync() is not { Selected.Count: > 0 } found)
        {
            return;
        }

        var all = found.All;
        var indexes = found.Selected.Select(id => all.IndexOf(id)).Order().ToList();
        Id<MediaItem>? before;
        if (delta < 0)
        {
            if (indexes[0] == 0)
            {
                return;
            }

            before = all[indexes[0] - 1];
        }
        else
        {
            var last = indexes[^1];
            if (last >= all.Count - 1)
            {
                return;
            }

            before = last + 2 < all.Count ? all[last + 2] : null;
        }

        await MoveAsync(found, before);
    }

    // Says where the first moved item ended up, "Moved to position 3 of 214", which a screen reader announces with the toast.
    private Task MoveAsync(OrderedSelection found, Id<MediaItem>? before)
    {
        var target = before is { } id ? found.All.IndexOf(id) : found.All.Count;
        var position = target - found.Selected.Count(item => found.All.IndexOf(item) < target) + 1;
        return membership.ReorderAsync(found.Collection, found.Selected, before, (position, found.All.Count));
    }

    private async Task<OrderedSelection?> SelectionInOrderAsync()
    {
        if (!CanReorder || membership.OpenCollection() is not { } open)
        {
            return null;
        }

        var all = await results.GetIdsAsync(0, int.MaxValue, null, CancellationToken.None);
        var chosen = (await membership.SelectedIdsAsync()).ToHashSet();
        return new OrderedSelection(open.Id, [.. all], [.. all.Where(chosen.Contains)]);
    }

    /// <summary>
    /// The open collection with every result in order and the selected ones among them.
    /// </summary>
    /// <param name="Collection">The collection.</param>
    /// <param name="All">The results in their order.</param>
    /// <param name="Selected">The selected results in their order.</param>
    internal sealed record OrderedSelection(Id<Domain.Collections.Collection> Collection, List<Id<MediaItem>> All, List<Id<MediaItem>> Selected);
}
