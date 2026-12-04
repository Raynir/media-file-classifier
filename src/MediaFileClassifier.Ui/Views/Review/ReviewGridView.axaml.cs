using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.Review;

namespace MediaFileClassifier.Ui.Views.Review;

/// <summary>
/// Grid review: a page of the review queue as tiles (E08-S04).
/// </summary>
public partial class ReviewGridView : UserControl
{
    private const double ViewportMargin = 600;
    private ReviewGridViewModel? model;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReviewGridView"/> class.
    /// </summary>
    public ReviewGridView()
    {
        InitializeComponent();
        Tiles.ContainerPrepared += (_, e) =>
        {
            e.Container.EffectiveViewportChanged += OnTileViewportChanged;
            if (e.Container.DataContext is ReviewTileViewModel tile && IsNearViewport(e.Container))
            {
                model?.LoadThumbnail(tile);
            }
        };
        Tiles.ContainerClearing += (_, e) =>
        {
            e.Container.EffectiveViewportChanged -= OnTileViewportChanged;
            (e.Container.DataContext as ReviewTileViewModel)?.Clear();
        };
        PageSizeBox.SelectionChanged += OnPageSizeSelected;
        Tiles.AddHandler(PointerPressedEvent, OnTilePressed, RoutingStrategies.Tunnel | RoutingStrategies.Bubble);
        Tiles.DoubleTapped += OnTileDoubleTapped;
        KeyDown += OnKeyDown;
        AttachedToVisualTree += (_, _) =>
        {
            if (model is not null && TopLevel.GetTopLevel(this) is { } top)
            {
                model.RenderScaling = top.RenderScaling;
            }
        };
        DataContextChanged += (_, _) => Attach(DataContext as ReviewGridViewModel);
    }

    private void Attach(ReviewGridViewModel? next)
    {
        if (model is not null)
        {
            model.PropertyChanged -= OnModelChanged;
        }

        model = next;
        if (model is null)
        {
            return;
        }

        model.PropertyChanged += OnModelChanged;
        PageSizeBox.ItemsSource = ReviewGridViewModel.PageSizes.Select(model.PageSizeText).ToList();
        SyncPageSize();
        SyncSelectionClass();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ReviewGridViewModel.PageSize):
                SyncPageSize();
                break;
            case nameof(ReviewGridViewModel.HasSelection):
                SyncSelectionClass();
                break;
            case nameof(ReviewGridViewModel.FocusedTile):
                ScrollToFocused();
                break;
        }
    }

    // A tile loads its picture when it is within a screen or so of the viewport, and lets go of it when it is far away.
    private void OnTileViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (sender is not Control { DataContext: ReviewTileViewModel tile } container || model is null)
        {
            return;
        }

        var near = e.EffectiveViewport.Inflate(new Thickness(0, ViewportMargin)).Intersects(new Rect(container.Bounds.Size));
        if (near)
        {
            model.LoadThumbnail(tile);
        }
        else if (e.EffectiveViewport.Height > 0)
        {
            tile.Clear();
        }
    }

    private bool IsNearViewport(Control container) =>
        Scroller.Bounds.Height <= 0 || container.TranslatePoint(default, Scroller) is not { } point || (point.Y < Scroller.Bounds.Height + ViewportMargin && point.Y + container.Bounds.Height > -ViewportMargin);

    private void SyncPageSize()
    {
        if (model is null)
        {
            return;
        }

        var index = ReviewGridViewModel.PageSizes.ToList().IndexOf(model.PageSize);
        if (index >= 0 && PageSizeBox.SelectedIndex != index)
        {
            PageSizeBox.SelectedIndex = index;
        }
    }

    private void SyncSelectionClass() => Tiles.Classes.Set("AnySelected", model?.HasSelection ?? false);

    private void OnPageSizeSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (model is not null && PageSizeBox.SelectedIndex is >= 0 and var index && ReviewGridViewModel.PageSizes[index] != model.PageSize)
        {
            model.PageSize = ReviewGridViewModel.PageSizes[index];
        }
    }

    private void OnTilePressed(object? sender, PointerPressedEventArgs e)
    {
        if (model is null || e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var tile = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().Select(control => control.DataContext).OfType<ReviewTileViewModel>().FirstOrDefault();
        if (tile is null)
        {
            return;
        }

        Focus();
        var mode = e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            ? ReviewSelectMode.Range
            : e.KeyModifiers.HasFlag(KeyModifiers.Control) ? ReviewSelectMode.Toggle : ReviewSelectMode.Replace;

        // A click on the checkbox corner flips the tile, as the box shows.
        if (mode == ReviewSelectMode.Replace && e.Source is Visual source && source.GetSelfAndVisualAncestors().Any(visual => (visual as Control)?.Name == "TileCheck"))
        {
            mode = ReviewSelectMode.Toggle;
        }

        model.Select(tile, mode);
    }

    private void OnTileDoubleTapped(object? sender, TappedEventArgs e)
    {
        var tile = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().Select(control => control.DataContext).OfType<ReviewTileViewModel>().FirstOrDefault();
        if (model is not null && tile is not null)
        {
            e.Handled = true;
            model.Open(tile);
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (model is null || e.Handled || e.Source is TextBox or ComboBox or Slider)
        {
            return;
        }

        var columns = Columns();
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Left:
                model.MoveFocus(-1, shift);
                break;
            case Key.Right:
                model.MoveFocus(1, shift);
                break;
            case Key.Up:
                model.MoveFocus(-columns, shift);
                break;
            case Key.Down:
                model.MoveFocus(columns, shift);
                break;
            case Key.Space:
                model.ToggleFocused();
                break;
            case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                if (!model.OpenSelected())
                {
                    return;
                }

                break;
            case Key.A when e.KeyModifiers == KeyModifiers.Control:
                model.SelectAll();
                break;
            case Key.PageUp:
                if (model.PreviousPageCommand.CanExecute(null))
                {
                    _ = model.PreviousPageCommand.ExecuteAsync(null);
                }

                break;
            case Key.PageDown:
                if (model.NextPageCommand.CanExecute(null))
                {
                    _ = model.NextPageCommand.ExecuteAsync(null);
                }

                break;
            default:
                return;
        }

        e.Handled = true;
    }

    // The tiles in the first row of the wrap panel.
    private int Columns()
    {
        var children = Tiles.ItemsPanelRoot?.Children;
        if (children is null || children.Count == 0)
        {
            return 1;
        }

        var top = children[0].Bounds.Y;
        return Math.Max(1, children.Count(child => Math.Abs(child.Bounds.Y - top) < 1));
    }

    private void ScrollToFocused()
    {
        if (model?.FocusedTile is not { } tile)
        {
            return;
        }

        // A page that was just read has no containers yet: scroll once the layout has made them.
        Dispatcher.UIThread.Post(() => Tiles.ContainerFromItem(tile)?.BringIntoView(), DispatcherPriority.Loaded);
    }
}
