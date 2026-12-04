using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.UseCases.Review.GetReviewQueuePage;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// The switch between the grid and Single review (E08-S04-T03): opening Single at a tile, and coming back to the page
/// that holds the item Single review was on.
/// </summary>
public sealed partial class ReviewGridViewModel
{
    /// <summary>
    /// Raised when a tile is opened (double click, Enter, the Open button, G): Single review opens at that item and
    /// continues through the whole queue from there.
    /// </summary>
    public event EventHandler<ReviewTileViewModel>? OpenRequested;

    /// <summary>
    /// Opens Single review at a tile.
    /// </summary>
    /// <param name="tile">The tile.</param>
    public void Open(ReviewTileViewModel tile)
    {
        ArgumentNullException.ThrowIfNull(tile);

        OpenRequested?.Invoke(this, tile);
    }

    /// <summary>
    /// Opens Single review at the first selected tile, else the focused one, else the first of the page.
    /// </summary>
    /// <returns><see langword="true"/> if there was a tile to open.</returns>
    public bool OpenSelected()
    {
        var tile = Tiles.FirstOrDefault(candidate => candidate.IsSelected) ?? FocusedTile ?? Tiles.FirstOrDefault();
        if (tile is null || !IsActive)
        {
            return false;
        }

        Open(tile);
        return true;
    }

    /// <summary>
    /// Opens Single review at the first selected tile (the Open button, Enter).
    /// </summary>
    [RelayCommand]
    public void OpenSelectedTile() => OpenSelected();

    /// <summary>
    /// Reads the shown page again from where it starts and goes on to the page that holds a queue place, focusing its tile
    /// (or, when that item was decided meanwhile, the item that follows it). The selection and the page size are kept.
    /// </summary>
    /// <param name="position">The place in the queue, e.g. the item Single review was on.</param>
    /// <returns>A task that completes when the page is shown.</returns>
    public async Task ShowAroundAsync(ReviewQueuePosition position)
    {
        ArgumentNullException.ThrowIfNull(position);

        if (!IsActive)
        {
            return;
        }

        var selected = Tiles.Where(tile => tile.IsSelected).Select(tile => tile.Id).ToHashSet();
        await LoadPageAsync();

        // Walk the pages forward until the item is on one. If it was decided meanwhile, the first item after it (read once)
        // is what the page shows instead.
        ReviewTileViewModel? found = null;
        var probed = false;
        Id<MediaItem>? following = null;
        while (found is null)
        {
            found = Tiles.FirstOrDefault(tile => tile.Id == position.ItemId);
            if (found is null)
            {
                if (!probed)
                {
                    probed = true;
                    var next = await sender.Send(new GetReviewQueuePageQuery(scope, order, position, 1));
                    following = next.Count > 0 ? next[0].ItemId : null;
                }

                found = following is { } id ? Tiles.FirstOrDefault(tile => tile.Id == id) : null;
            }

            if (found is null && CanGoNext)
            {
                await NextPageAsync();
            }
            else
            {
                break;
            }
        }

        if (found is not null)
        {
            foreach (var tile in Tiles.Where(tile => selected.Contains(tile.Id)))
            {
                tile.IsSelected = true;
            }

            UpdateSelection();
            Focus(found);
        }
    }
}
