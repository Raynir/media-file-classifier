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

    // How often a selection rectangle held at an edge scrolls on, about as often as a system drag repeats.
    private static readonly TimeSpan BandScrollInterval = TimeSpan.FromMilliseconds(50);

    private ThumbnailGridViewModel? viewModel;
    private Point? dragOrigin;
    private PointerPressedEventArgs? dragTrigger;
    private int? deferredClick;

    // A left press on empty space: a click that deselects on release, or the start of a selection rectangle (E14-S11).
    private EmptyPress? emptyPress;
    private Point bandPointer;
    private UiTimer? bandScrollTimer;
    private Window? window;

    /// <summary>
    /// Initializes a new instance of the <see cref="ThumbnailGridView"/> class.
    /// </summary>
    public ThumbnailGridView()
    {
        InitializeComponent();
        InitializeHoverPreview();
        Scroller.ScrollChanged += (_, _) =>
        {
            ReportViewport();
            AlignHeader();
            MoveRubberBand();
        };
        Scroller.SizeChanged += (_, _) => ReportViewport();
        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        AddHandler(DoubleTappedEvent, OnDoubleTapped);
        Scroller.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        Scroller.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.AddHandler(PointerCaptureLostEvent, (_, _) => CancelPendingDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        RowsControl.AddHandler(PointerCaptureLostEvent, OnPointerCaptureLost, RoutingStrategies.Direct, handledEventsToo: true);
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
        DragAutoScroll.Apply(Scroller, e.GetPosition(Scroller).Y);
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

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (viewModel is not null)
        {
            viewModel.ScrollRequested -= OnScrollRequested;
            viewModel.FocusRequested -= OnFocusRequested;
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            viewModel.CancelRubberBand();
            EndRubberBandView();
        }

        emptyPress = null;
        bandScrollTimer = null;

        viewModel = DataContext as ThumbnailGridViewModel;
        HookPreviews(viewModel?.HoverPreviews);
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
        window = TopLevel.GetTopLevel(this) as Window;
        if (window is not null)
        {
            window.Deactivated += OnWindowDeactivated;
            HookPreviewWindow(window);
        }

        HookPreviews(viewModel?.HoverPreviews);
        ReportViewport();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (window is not null)
        {
            window.Deactivated -= OnWindowDeactivated;
            UnhookPreviewWindow(window);
            window = null;
        }

        CancelRubberBand();
        HookPreviews(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => CancelRubberBand();

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // Each of these moves or covers the tiles.
        if (e.PropertyName is nameof(ThumbnailGridViewModel.IsListView) or nameof(ThumbnailGridViewModel.TileSize)
            || (e.PropertyName == nameof(ThumbnailGridViewModel.IsRubberBandSelecting) && viewModel?.IsRubberBandSelecting == true))
        {
            StopHoverPreview();
        }

        if (e.PropertyName == nameof(ThumbnailGridViewModel.IsListView))
        {
            ApplyViewMode();
        }
        else if (e.PropertyName == nameof(ThumbnailGridViewModel.IsRubberBandSelecting) && viewModel?.IsRubberBandSelecting == false)
        {
            EndRubberBandView();
        }
    }

    /// <summary>
    /// Shows the rows as grid tiles or list rows (E14-S02); the list scrolls sideways when its columns are wider.
    /// </summary>
    private void ApplyViewMode()
    {
        var list = viewModel?.IsListView == true;
        RowsControl.Classes.Set("List", list);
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
        // During a selection rectangle's drag Ctrl+wheel scrolls like the wheel, and the tile size stays (E14-S11).
        if (viewModel is null || viewModel.IsRubberBandSelecting || (e.KeyModifiers & KeyModifiers.Control) == 0 || e.Delta.Y == 0)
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
            _ = viewModel.ViewAsync(tile);
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(Scroller);
        if (viewModel is null || (e.Source as Visual)?.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null)
        {
            return;
        }

        if (viewModel.IsRubberBandSelecting)
        {
            // Another button during the rectangle's drag does nothing.
            e.Handled = true;
            return;
        }

        emptyPress = null;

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
        else
        {
            PressEmptySpace(e, point.Position, control || shift);
        }
    }

    // A drag from here draws a selection rectangle; a click deselects on release (D1367). A finger scrolls instead,
    // and picking a collection's cover draws nothing.
    private void PressEmptySpace(PointerPressedEventArgs e, Point position, bool add)
    {
        var draws = e.Pointer.Type != PointerType.Touch && viewModel!.Header is not { IsPicking: true };
        if (draws)
        {
            // A pen draws instead of scrolling. The capture goes to the rows as a whole, as a row under the pointer can
            // be reused, and stays inside the scroll viewer's content, so the wheel still scrolls.
            e.PreventGestureRecognition();
            e.Pointer.Capture(RowsControl);
        }

        emptyPress = new EmptyPress(e.Pointer, position, e.GetPosition(RowsControl), add, draws);
    }

    private void UpdateEmptyPress(PointerEventArgs e, EmptyPress press)
    {
        var point = e.GetCurrentPoint(Scroller);
        if (!point.Properties.IsLeftButtonPressed)
        {
            emptyPress = null;
            viewModel!.CancelRubberBand();
            return;
        }

        bandPointer = point.Position;
        if (viewModel!.IsRubberBandSelecting)
        {
            MoveRubberBand();
            return;
        }

        var offset = point.Position - press.Origin;
        if (Math.Abs(offset.X) < DragDistance && Math.Abs(offset.Y) < DragDistance)
        {
            return;
        }

        if (!press.Draws)
        {
            emptyPress = null;
            return;
        }

        viewModel.IsFocusVisible = false;
        viewModel.BeginRubberBand(press.Start, press.Add);

        // Esc belongs to the rectangle, not to the window's "Select none".
        Shortcuts.Shortcuts.SetOwnKeys(Scroller, "Escape");
        bandScrollTimer ??= CreateBandScrollTimer();
        bandScrollTimer.Start();
        MoveRubberBand();
    }

    private UiTimer CreateBandScrollTimer()
    {
        var timer = new UiTimer(viewModel!.Clock, BandScrollInterval);
        timer.Tick += (_, _) => DragAutoScroll.Apply(Scroller, bandPointer.Y, 2 * DragAutoScroll.MaxStep);
        return timer;
    }

    // Follows the pointer, or the content as it scrolls under a still pointer.
    private void MoveRubberBand()
    {
        if (emptyPress is not { } press || viewModel is not { IsRubberBandSelecting: true })
        {
            return;
        }

        var end = Scroller.TranslatePoint(bandPointer, RowsControl) ?? press.Start;
        viewModel.UpdateRubberBand(end);
        var area = new Rect(press.Start, end).Normalize();
        var origin = RowsControl.TranslatePoint(area.TopLeft, GridHost) ?? default;
        Canvas.SetLeft(RubberBandBox, origin.X);
        Canvas.SetTop(RubberBandBox, origin.Y);
        RubberBandBox.Width = area.Width;
        RubberBandBox.Height = area.Height;
        RubberBandBox.IsVisible = true;
    }

    private void CancelRubberBand()
    {
        emptyPress = null;
        viewModel?.CancelRubberBand();
    }

    // Takes the rectangle off the screen, however it ended.
    private void EndRubberBandView()
    {
        bandScrollTimer?.Stop();
        RubberBandBox.IsVisible = false;
        Scroller.ClearValue(Shortcuts.Shortcuts.OwnKeysProperty);
        var pointer = emptyPress?.Pointer;
        emptyPress = null;
        pointer?.Capture(null);
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (emptyPress is { } press && press.Pointer == e.Pointer && !ReferenceEquals(e.Pointer.Captured, RowsControl))
        {
            CancelRubberBand();
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (viewModel is not null && emptyPress is { } press && press.Pointer == e.Pointer)
        {
            UpdateEmptyPress(e, press);
            return;
        }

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
        if (viewModel is not null && emptyPress is { } press && press.Pointer == e.Pointer)
        {
            ReleaseEmptySpace(e, press);
            return;
        }

        dragOrigin = null;
        if (deferredClick is { } index && viewModel is not null)
        {
            deferredClick = null;
            _ = viewModel.ClickAsync(index, SelectionGesture.Replace);
        }
    }

    private void ReleaseEmptySpace(PointerReleasedEventArgs e, EmptyPress press)
    {
        if (e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        if (viewModel!.IsRubberBandSelecting)
        {
            bandPointer = e.GetPosition(Scroller);
            MoveRubberBand();
            _ = viewModel.CompleteRubberBandAsync();
            return;
        }

        emptyPress = null;
        if (!press.Add)
        {
            // A click on the space between tiles deselects everything, as in Windows Explorer.
            viewModel.IsFocusVisible = false;
            viewModel.ClearSelection();
        }
    }

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (viewModel?.IsRubberBandSelecting == true)
        {
            e.Handled = true;
            return;
        }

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

        if (viewModel.IsRubberBandSelecting)
        {
            // Esc drops the rectangle, and the keys that move the focus wait until it's released.
            if (e.Key == Key.Escape)
            {
                CancelRubberBand();
                e.Handled = true;
            }
            else if (MoveFor(e.Key) is not null || e.Key == Key.Space)
            {
                e.Handled = true;
            }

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

    private sealed record EmptyPress(IPointer Pointer, Point Origin, Point Start, bool Add, bool Draws);
}
