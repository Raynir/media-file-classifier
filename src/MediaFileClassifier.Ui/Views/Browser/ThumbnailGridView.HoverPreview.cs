using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Browser.Previews;

namespace MediaFileClassifier.Ui.Views.Browser;

/// <summary>
/// Hover previews (E14-S09): tells <see cref="HoverPreviewController"/> which tile the pointer rests on and when to
/// stop, and puts the playing preview into that tile. Only the pointer's own movement starts a wait, so a wheel scroll
/// never starts a chain of previews.
/// </summary>
public partial class ThumbnailGridView
{
    private HoverPreviewController? previews;
    private Panel? previewPanel;
    private Control? hoverTile;
    private Control? previewView;
    private Point? hoverPoint;

    private void InitializeHoverPreview()
    {
        Scroller.LayoutUpdated += OnHoverLayoutUpdated;
        Scroller.AddHandler(PointerMovedEvent, OnHoverMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.PointerExited += (_, _) =>
        {
            hoverPoint = null;
            StopHoverPreview();
        };
        Scroller.AddHandler(PointerPressedEvent, (_, _) => StopHoverPreview(), RoutingStrategies.Tunnel, handledEventsToo: true);
        Scroller.AddHandler(ContextRequestedEvent, (_, _) => StopHoverPreview(), RoutingStrategies.Tunnel, handledEventsToo: true);
        Scroller.AddHandler(DragDrop.DragEnterEvent, (_, _) => StopHoverPreview(), RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.ScrollChanged += (_, e) =>
        {
            if (e.OffsetDelta != default)
            {
                StopHoverPreview();
            }
        };
    }

    private void HookPreviews(HoverPreviewController? controller)
    {
        if (ReferenceEquals(controller, previews))
        {
            return;
        }

        if (previews is not null)
        {
            previews.Stop();
            previews.Changed -= OnPreviewChanged;
        }

        previews = controller;
        if (previews is not null)
        {
            previews.Changed += OnPreviewChanged;
        }
    }

    // A menu opened from the keyboard takes no pointer event, and a minimized or hidden window is seen by nobody.
    private void HookPreviewWindow(Window target)
    {
        target.Deactivated += OnPreviewWindowDeactivated;
        target.PropertyChanged += OnPreviewWindowChanged;
        target.AddHandler(MenuItem.SubmenuOpenedEvent, OnSubmenuOpened, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void UnhookPreviewWindow(Window target)
    {
        target.Deactivated -= OnPreviewWindowDeactivated;
        target.PropertyChanged -= OnPreviewWindowChanged;
        target.RemoveHandler(MenuItem.SubmenuOpenedEvent, OnSubmenuOpened);
    }

    private void OnPreviewWindowDeactivated(object? sender, EventArgs e) => StopHoverPreview();

    private void OnSubmenuOpened(object? sender, RoutedEventArgs e) => StopHoverPreview();

    private void OnPreviewWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is Window { WindowState: WindowState.Minimized } or Window { IsVisible: false })
        {
            StopHoverPreview();
        }
    }

    private void StopHoverPreview() => previews?.Stop();

    private void OnHoverMoved(object? sender, PointerEventArgs e)
    {
        if (previews is null || viewModel is null || e.Pointer.Type == PointerType.Touch)
        {
            return;
        }

        var point = e.GetCurrentPoint(null);
        if (point.Position == hoverPoint)
        {
            return;
        }

        hoverPoint = point.Position;
        var pressed = point.Properties.IsLeftButtonPressed || point.Properties.IsRightButtonPressed || point.Properties.IsMiddleButtonPressed;
        if (pressed || viewModel.IsListView || viewModel.IsRubberBandSelecting || ItemDragPayload.Current is not null
            || ItemMenu.IsOpen || TileOf(e.Source) is not { } tile)
        {
            StopHoverPreview();
            return;
        }

        hoverTile = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(found => found.Classes.Contains("ThumbnailTile"));
        previews.Rest(tile);
    }

    // The tiles can move under a pointer that didn't, e.g. when a banner appears above the grid.
    private void OnHoverLayoutUpdated(object? sender, EventArgs e)
    {
        if (previews?.Tile is null || hoverTile is null || hoverPoint is not { } point || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        if (top.TranslatePoint(point, hoverTile) is not { } inTile || !new Rect(hoverTile.Bounds.Size).Contains(inTile))
        {
            StopHoverPreview();
        }
    }

    // One preview moves between tiles: it goes in above the tile's thumbnail and under its badges, and out again.
    private void OnPreviewChanged(object? sender, EventArgs e)
    {
        if (previewView is not null)
        {
            previewPanel?.Children.Remove(previewView);
            previewView = null;
            previewPanel = null;
        }

        if (previews is not { Preview: { } preview, Tile: { } tile })
        {
            return;
        }

        var panel = RowsControl.GetVisualDescendants().OfType<Panel>()
            .FirstOrDefault(found => found.Name == "TileImage" && ReferenceEquals(found.DataContext, tile));
        if (panel is null)
        {
            previews.Stop();
            return;
        }

        previewPanel = panel;
        previewView = preview.View;
        previewView.IsHitTestVisible = false;
        panel.Children.Insert(1, previewView);
    }
}
