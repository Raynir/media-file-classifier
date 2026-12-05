using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.ViewModels.Browser;

namespace MediaFileClassifier.Ui.Views.Browser;

/// <summary>
/// The virtualised thumbnail grid (E14-S01). Tells the view model what's on screen, scrolls when it asks, and turns
/// Ctrl+wheel and double-clicks into size changes and opening items. Clicks and navigation keys change the selection
/// (E14-S03); the scroll viewer keeps keyboard focus, because tile views are reused for other items as the grid
/// scrolls.
/// </summary>
public partial class ThumbnailGridView : UserControl
{
    // How far the pointer moves with the button down before a drag of the selection starts, in pixels.
    private const double DragDistance = 6;

    private ThumbnailGridViewModel? viewModel;
    private Point? dragOrigin;
    private PointerPressedEventArgs? dragTrigger;
    private int? deferredClick;

    /// <summary>
    /// Initializes a new instance of the <see cref="ThumbnailGridView"/> class.
    /// </summary>
    public ThumbnailGridView()
    {
        InitializeComponent();
        Scroller.ScrollChanged += (_, _) =>
        {
            ReportViewport();
            AlignHeader();
        };
        Scroller.SizeChanged += (_, _) => ReportViewport();
        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        AddHandler(DoubleTappedEvent, OnDoubleTapped);
        Scroller.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        Scroller.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.AddHandler(PointerCaptureLostEvent, (_, _) => CancelPendingDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Scroller.LostFocus += (_, _) => viewModel?.IsFocusVisible = false;
        Scroller.AddHandler(ContextRequestedEvent, OnContextRequested, RoutingStrategies.Tunnel);
        ListHeader.SortRequested += (_, column) => viewModel?.SortByColumn(column);

        // Items dragged inside an open collection in its manual order are dropped between the others (D702).
        DragDrop.SetAllowDrop(Scroller, true);
        Scroller.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        Scroller.AddHandler(DragDrop.DragLeaveEvent, (_, _) => InsertionLine.IsVisible = false);
        Scroller.AddHandler(DragDrop.DropEvent, OnDrop);

        // An image file dropped on the header's cover becomes the collection's cover (E11-S03-T03).
        DragDrop.SetAllowDrop(HeaderCover, true);
        HeaderCover.AddHandler(DragDrop.DragOverEvent, OnCoverDragOver);
        HeaderCover.AddHandler(DragDrop.DropEvent, OnCoverDrop);
    }

    private void OnCoverDragOver(object? sender, DragEventArgs e)
    {
        var accepts = viewModel?.Header is { HasCoverCommands: true } && e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = accepts ? DragDropEffects.Copy : DragDropEffects.None;

        // Handled either way, so the window's import of dropped files never takes an image meant for the cover.
        e.Handled = true;
    }

    private void OnCoverDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        var path = (e.DataTransfer.TryGetFiles() ?? []).Select(file => file.TryGetLocalPath()).FirstOrDefault(found => found is not null);
        if (path is not null && viewModel?.Header is { } header)
        {
            // After the drop completes, like the window's own drops.
            Dispatcher.UIThread.Post(() => _ = header.DropCoverImageAsync(path));
        }
    }

    private static bool IsItemDrag(DragEventArgs e) => ItemDragPayload.Current is not null && e.DataTransfer.Contains(ItemDragPayload.Format);

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (viewModel is not { Ordering.CanReorder: true } || !IsItemDrag(e))
        {
            e.DragEffects = DragDropEffects.None;
            InsertionLine.IsVisible = false;
            return;
        }

        e.DragEffects = DragDropEffects.Move;
        e.Handled = true;
        AutoScroll(e.GetPosition(Scroller).Y);
        ShowInsertionLine(InsertionIndexAt(e));
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        InsertionLine.IsVisible = false;
        if (viewModel is not { Ordering.CanReorder: true } || !IsItemDrag(e))
        {
            return;
        }

        e.Handled = true;
        await viewModel.DropReorderAsync(InsertionIndexAt(e));
    }

    private int InsertionIndexAt(DragEventArgs e)
    {
        var point = e.GetPosition(RowsControl);
        return viewModel!.InsertionIndexAt(point.X, point.Y);
    }

    // Draws the line in the gap, in the host's coordinates so that scrolling and the grid's margin count.
    private void ShowInsertionLine(int index)
    {
        var (x, y, length, horizontal) = viewModel!.InsertionLineAt(index);
        var origin = RowsControl.TranslatePoint(new Point(x, y), GridHost) ?? default;
        InsertionLine.Width = horizontal ? Math.Max(0, Scroller.Viewport.Width) : 2;
        InsertionLine.Height = horizontal ? 2 : length;
        InsertionLine.Margin = new Thickness(Math.Max(0, origin.X - (horizontal ? 0 : 1)), origin.Y, 0, 0);
        InsertionLine.IsVisible = true;
    }

    // Scrolls while the pointer is near the top or bottom edge of the results, faster the nearer it is.
    private void AutoScroll(double y)
    {
        const double edge = 48;
        const double maxStep = 24;
        var height = Scroller.Viewport.Height;
        var step = y < edge ? -((edge - y) / edge * maxStep) : y > height - edge ? (y - (height - edge)) / edge * maxStep : 0;
        if (step != 0)
        {
            Scroller.Offset = new Vector(Scroller.Offset.X, Math.Clamp(Scroller.Offset.Y + step, 0, Math.Max(0, Scroller.Extent.Height - height)));
        }
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (viewModel is not null)
        {
            viewModel.ScrollRequested -= OnScrollRequested;
            viewModel.FocusRequested -= OnFocusRequested;
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        viewModel = DataContext as ThumbnailGridViewModel;
        if (viewModel is not null)
        {
            viewModel.ScrollRequested += OnScrollRequested;
            viewModel.FocusRequested += OnFocusRequested;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            ApplyViewMode();
            ReportViewport();
        }
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ReportViewport();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ThumbnailGridViewModel.IsListView))
        {
            ApplyViewMode();
        }
    }

    /// <summary>
    /// Shows the rows as grid tiles or list rows (E14-S02); the list scrolls sideways when its columns are wider.
    /// </summary>
    private void ApplyViewMode()
    {
        var list = viewModel?.IsListView == true;
        RowsControl.TileTemplate = (IDataTemplate)Resources[list ? "ListRowTemplate" : "ThumbnailTileTemplate"]!;
        Scroller.HorizontalScrollBarVisibility = list ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        if (!list)
        {
            Scroller.Offset = new Vector(0, Scroller.Offset.Y);
        }

        AlignHeader();
    }

    /// <summary>
    /// Keeps the list header over its columns as the list scrolls sideways.
    /// </summary>
    private void AlignHeader() => ListHeader.Margin = new Thickness(RowsControl.Margin.Left - Scroller.Offset.X, 0, 0, 0);

    private void OnFocusRequested(object? sender, EventArgs e) => Scroller.Focus(NavigationMethod.Tab);

    private static ThumbnailTileViewModel? TileOf(object? source) =>
        (source as StyledElement)?.DataContext as ThumbnailTileViewModel;

    private static GridMove? MoveFor(Key key) => key switch
    {
        Key.Left => GridMove.Left,
        Key.Right => GridMove.Right,
        Key.Up => GridMove.Up,
        Key.Down => GridMove.Down,
        Key.PageUp => GridMove.PageUp,
        Key.PageDown => GridMove.PageDown,
        Key.Home => GridMove.Home,
        Key.End => GridMove.End,
        _ => null,
    };

    private void ReportViewport()
    {
        if (viewModel is null || Scroller.Viewport.Width <= 0)
        {
            return;
        }

        var width = Scroller.Viewport.Width - RowsControl.Margin.Left - RowsControl.Margin.Right;
        viewModel.UpdateViewport(width, Scroller.Offset.Y, Scroller.Viewport.Height, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    private void OnScrollRequested(object? sender, double offset) =>
        Dispatcher.UIThread.Post(() => Scroller.Offset = new Vector(Scroller.Offset.X, offset), DispatcherPriority.Loaded);

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (viewModel is null || (e.KeyModifiers & KeyModifiers.Control) == 0 || e.Delta.Y == 0)
        {
            return;
        }

        if (e.Delta.Y > 0)
        {
            viewModel.Larger();
        }
        else
        {
            viewModel.Smaller();
        }

        e.Handled = true;
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (viewModel is not null && TileOf(e.Source) is { } tile)
        {
            _ = viewModel.OpenAsync(tile);
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(Scroller);
        if (viewModel is null || (e.Source as Visual)?.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null)
        {
            return;
        }

        Scroller.Focus(NavigationMethod.Pointer);
        if (point.Properties.IsRightButtonPressed)
        {
            // As in Windows Explorer: an unselected tile becomes the selection, a selected one keeps it, and the
            // space between tiles deselects, so the context menu then has nothing to show.
            if (TileOf(e.Source) is { Index: >= 0 } target)
            {
                _ = viewModel.ClickAsync(target.Index, target.IsSelected ? SelectionGesture.FocusOnly : SelectionGesture.Replace);
            }
            else
            {
                viewModel.ClearSelection();
            }

            return;
        }

        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        var control = (e.KeyModifiers & KeyModifiers.Control) != 0;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (TileOf(e.Source) is { Index: >= 0 } tile)
        {
            // The heart on the tile marks or unmarks just that item and leaves the selection alone (E11-S01).
            if (e.Source is Visual source && source.GetSelfAndVisualAncestors().OfType<Border>().Any(border => border.Classes.Contains("TileFavorite")))
            {
                e.Handled = true;
                _ = viewModel.ToggleFavoriteAsync(tile);
                return;
            }

            var gesture = shift
                ? control ? SelectionGesture.AddRange : SelectionGesture.Range
                : control ? SelectionGesture.Toggle : SelectionGesture.Replace;

            // A press and a move of a few pixels drags the selection onto a collection (E11-S02-T03).
            dragOrigin = point.Position;
            dragTrigger = e;
            deferredClick = null;
            if (gesture == SelectionGesture.Replace && tile.IsSelected && viewModel.Selection.Count > 1 && e.ClickCount < 2)
            {
                // The selection of several items stays so it can be dragged; a click that doesn't drag selects just this one on release.
                deferredClick = tile.Index;
            }
            else if (e.ClickCount < 2)
            {
                // A double-click's second press keeps the selection the first one made.
                _ = viewModel.ClickAsync(tile.Index, gesture);
            }
        }
        else if (!control && !shift)
        {
            // A click on the space between tiles deselects everything, as in Windows Explorer.
            viewModel.IsFocusVisible = false;
            viewModel.ClearSelection();
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (dragOrigin is not { } origin || viewModel is null)
        {
            return;
        }

        var point = e.GetCurrentPoint(Scroller);
        if (!point.Properties.IsLeftButtonPressed)
        {
            dragOrigin = null;
            return;
        }

        var offset = point.Position - origin;
        if (Math.Abs(offset.X) < DragDistance && Math.Abs(offset.Y) < DragDistance)
        {
            return;
        }

        dragOrigin = null;
        deferredClick = null;
        if (dragTrigger is { } trigger && viewModel.BeginItemDrag() is { } payload)
        {
            _ = DragAsync(trigger, payload);
        }
    }

    private static async Task DragAsync(PointerPressedEventArgs e, ItemDragPayload payload)
    {
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(ItemDragPayload.Format, "items"));
        ItemDragPayload.Current = payload;
        try
        {
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Copy | DragDropEffects.Move);
        }
        finally
        {
            ItemDragPayload.Current = null;
        }
    }

    private void CancelPendingDrag()
    {
        dragOrigin = null;
        deferredClick = null;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        dragOrigin = null;
        if (deferredClick is { } index && viewModel is not null)
        {
            deferredClick = null;
            _ = viewModel.ClickAsync(index, SelectionGesture.Replace);
        }
    }

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        // Right-click or the Menu key: fill the menu before it opens, and keep it shut when nothing applies.
        var entries = viewModel?.BuildContextMenu() ?? [];
        ItemMenu.ItemsSource = entries;
        e.Handled = entries.Count == 0;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (viewModel is null || e.Handled)
        {
            return;
        }

        if (e.Key == Key.Escape && viewModel.Header is { IsPicking: true } picking)
        {
            // Esc ends the pick of a cover item (E11-S03-T03).
            picking.CancelPickCommand.Execute(null);
            e.Handled = true;
            return;
        }

        var control = (e.KeyModifiers & KeyModifiers.Control) != 0;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (MoveFor(e.Key) is { } move && (e.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
        {
            _ = viewModel.MoveAsync(move, shift, control);
            e.Handled = true;
        }
        else if (e.Key == Key.Space && !shift && (e.KeyModifiers & KeyModifiers.Alt) == 0)
        {
            _ = viewModel.SelectFocusedAsync(toggle: control);
            e.Handled = true;
        }
    }
}
