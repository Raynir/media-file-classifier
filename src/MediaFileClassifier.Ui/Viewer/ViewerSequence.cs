using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.UseCases.Browsing;

namespace MediaFileClassifier.Ui.Viewer;

/// <summary>
/// The items the viewer goes through, in result order, as they were when it opened (MFC-487, DNEW-990): every result,
/// or the selected ones when several are selected. Only their IDs are kept.
/// </summary>
internal sealed class ViewerSequence
{
    private readonly List<Id<MediaItem>> ids;

    private ViewerSequence(List<Id<MediaItem>> ids, bool isPicked)
    {
        this.ids = ids;
        IsPicked = isPicked;
    }

    /// <summary>
    /// Gets a value indicating whether these are the selected items rather than every result.
    /// </summary>
    public bool IsPicked { get; }

    public int Count => ids.Count;

    /// <summary>
    /// Gets or sets the position of the shown item.
    /// </summary>
    public int Index { get; set; }

    public Id<MediaItem> Current => ids[Index];

    /// <summary>
    /// The items worth loading ahead (E14-S08): the next two and the previous one.
    /// </summary>
    /// <param name="wraps">Whether the first follows the last, as in a slideshow.</param>
    /// <returns>Their IDs, the nearest first, without the current one.</returns>
    public IReadOnlyList<Id<MediaItem>> Neighbours(bool wraps)
    {
        List<Id<MediaItem>> near = [];
        foreach (var offset in (int[])[1, 2, -1])
        {
            var index = wraps ? ((Index + offset) % Count + Count) % Count : Index + offset;
            if (index >= 0 && index < Count && index != Index && !near.Contains(ids[index]))
            {
                near.Add(ids[index]);
            }
        }

        return near;
    }

    /// <summary>
    /// Reads the sequence.
    /// </summary>
    /// <param name="source">The results.</param>
    /// <param name="selection">The selection; more than one selected item narrows the sequence to them.</param>
    /// <param name="start">The item opened. If it isn't one of the selected, the first selected one is current.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sequence, or <see langword="null"/> if the item isn't among the results.</returns>
    public static async Task<ViewerSequence?> LoadAsync(
        IMediaResultSource source, SelectionModel selection, Id<MediaItem> start, CancellationToken cancellationToken)
    {
        var picked = selection.Count > 1;
        var all = await source.GetIdsAsync(0, int.MaxValue, null, cancellationToken);

        // A search that starts over while it's read, e.g. during an import, answers with none: ask again.
        if (all.Count == 0)
        {
            all = await source.GetIdsAsync(0, int.MaxValue, null, cancellationToken);
        }

        List<Id<MediaItem>> ids = picked ? [.. all.Where(selection.IsSelected)] : [.. all];
        var index = ids.IndexOf(start);
        if (index < 0 && (!picked || ids.Count == 0 || selection.IsSelected(start)))
        {
            return null;
        }

        return new ViewerSequence(ids, picked) { Index = Math.Max(0, index) };
    }

    /// <summary>
    /// Drops the current item, which is no longer in the library; the next one takes its place.
    /// </summary>
    public void RemoveCurrent()
    {
        ids.RemoveAt(Index);
        Index = Math.Max(0, Math.Min(Index, ids.Count - 1));
    }
}
