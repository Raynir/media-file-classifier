using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// How a click changes the selection.
/// </summary>
public enum ReviewSelectMode
{
    /// <summary>Selects only the tile.</summary>
    Replace,

    /// <summary>Flips the tile and keeps the rest (Ctrl click, Space, the checkbox).</summary>
    Toggle,

    /// <summary>Selects the tiles from the last clicked one to this one (Shift click).</summary>
    Range,
}

/// <summary>
/// The selection of the review grid (E08-S04-T01, T02).
/// </summary>
public sealed partial class ReviewGridViewModel
{
    private int anchor = -1;

    /// <summary>
    /// Gets the number of selected tiles.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectionText))]
    public partial int SelectedCount { get; private set; }

    /// <summary>
    /// Gets the tile that has the keyboard focus, or <see langword="null"/>.
    /// </summary>
    public ReviewTileViewModel? FocusedTile { get; private set; }

    /// <summary>
    /// Gets a value indicating whether anything is selected (the selection bar shows).
    /// </summary>
    public bool HasSelection => SelectedCount > 0;

    /// <summary>
    /// Gets the "2 selected" text.
    /// </summary>
    public string SelectionText => localizer.Format("ReviewGrid_Selected", Format.Number(SelectedCount));

    /// <summary>
    /// Gets the selected tiles, in page order.
    /// </summary>
    public IReadOnlyList<ReviewTileViewModel> SelectedTiles => [.. Tiles.Where(tile => tile.IsSelected)];

    /// <summary>
    /// Selects with a click, Ctrl click or Shift click (E08-S04, D636).
    /// </summary>
    /// <param name="tile">The tile.</param>
    /// <param name="mode">How the click changes the selection.</param>
    public void Select(ReviewTileViewModel tile, ReviewSelectMode mode)
    {
        ArgumentNullException.ThrowIfNull(tile);

        var index = Tiles.IndexOf(tile);
        if (index < 0)
        {
            return;
        }

        switch (mode)
        {
            case ReviewSelectMode.Toggle:
                tile.IsSelected = !tile.IsSelected;
                anchor = index;
                break;
            case ReviewSelectMode.Range when anchor >= 0 && anchor < Tiles.Count:
                var (from, to) = anchor <= index ? (anchor, index) : (index, anchor);
                for (var position = 0; position < Tiles.Count; position++)
                {
                    Tiles[position].IsSelected = position >= from && position <= to;
                }

                break;
            default:
                foreach (var other in Tiles)
                {
                    other.IsSelected = ReferenceEquals(other, tile);
                }

                anchor = index;
                break;
        }

        Focus(tile);
        UpdateSelection();
    }

    /// <summary>
    /// Selects every tile of the page (Ctrl+A).
    /// </summary>
    public void SelectAll()
    {
        foreach (var tile in Tiles)
        {
            tile.IsSelected = true;
        }

        UpdateSelection();
    }

    /// <summary>
    /// Clears the selection (Esc, the Clear button).
    /// </summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void ClearSelection()
    {
        foreach (var tile in Tiles)
        {
            tile.IsSelected = false;
        }

        UpdateSelection();
    }

    /// <summary>
    /// Flips the selection of the focused tile (Space).
    /// </summary>
    public void ToggleFocused()
    {
        if (FocusedTile is { } tile)
        {
            Select(tile, ReviewSelectMode.Toggle);
        }
    }

    /// <summary>
    /// Moves the focus by a number of tiles (the arrow keys), and keeps it on the page.
    /// </summary>
    /// <param name="delta">The number of tiles; the view passes the row length for up and down.</param>
    /// <param name="extend">Whether the selection grows to the new tile (Shift).</param>
    public void MoveFocus(int delta, bool extend = false)
    {
        if (Tiles.Count == 0)
        {
            return;
        }

        var from = FocusedTile is { } focused ? Tiles.IndexOf(focused) : -1;
        var to = from < 0 ? 0 : Math.Clamp(from + delta, 0, Tiles.Count - 1);
        if (extend && from >= 0)
        {
            Select(Tiles[to], ReviewSelectMode.Range);
        }
        else
        {
            Focus(Tiles[to]);
        }
    }

    /// <summary>
    /// Puts the keyboard focus on a tile.
    /// </summary>
    /// <param name="tile">The tile, or <see langword="null"/> for none.</param>
    public void Focus(ReviewTileViewModel? tile)
    {
        if (ReferenceEquals(FocusedTile, tile))
        {
            return;
        }

        if (FocusedTile is { } old)
        {
            old.IsFocused = false;
        }

        FocusedTile = tile;
        if (tile is not null)
        {
            tile.IsFocused = true;
        }

        OnPropertyChanged(nameof(FocusedTile));
    }

    private void ResetSelection()
    {
        anchor = -1;
        PendingAction = null;
        FocusedTile = null;
        SelectedCount = 0;
        OnPropertyChanged(nameof(FocusedTile));
    }

    private void UpdateSelection()
    {
        SelectedCount = Tiles.Count(tile => tile.IsSelected);
        OnSelectionChanged();
    }

    partial void OnSelectionChanged();
}
