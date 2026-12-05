using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Navigation;

namespace MediaFileClassifier.Ui.Views.Navigation;

/// <summary>
/// The navigation panel: the sections as a tree when expanded, the icon rail when collapsed. Dropping on the window imports
/// files and folders (E03-S06). An entry or a section header can have a context menu and keys (E11-S02).
/// </summary>
public partial class NavigationPanelView : UserControl
{
    private NavigationEntry? dropTarget;

    /// <summary>
    /// Initializes a new instance of the <see cref="NavigationPanelView"/> class.
    /// </summary>
    public NavigationPanelView()
    {
        InitializeComponent();

        // Media items dragged from the grid (E11-S02-T03): a collection takes them, nothing else does. Files from
        // Explorer are left to the window's drop.
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => SetDropTarget(null, null));
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(ItemDragPayload.Format) || ItemDragPayload.Current is not { } payload)
        {
            return;
        }

        var entry = (e.Source as StyledElement)?.DataContext as NavigationEntry;
        SetDropTarget(entry is { DropItems: not null, DropHint: not null } ? entry : null, payload);
        e.DragEffects = dropTarget is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(ItemDragPayload.Format) || ItemDragPayload.Current is not { } payload)
        {
            return;
        }

        e.Handled = true;
        var drop = dropTarget?.DropItems;
        SetDropTarget(null, null);
        if (drop is not null)
        {
            // After the drop completes, so the drag in the grid ends first.
            Dispatcher.UIThread.Post(() => _ = drop(payload));
        }
    }

    private void SetDropTarget(NavigationEntry? entry, ItemDragPayload? payload)
    {
        if (ReferenceEquals(entry, dropTarget))
        {
            return;
        }

        dropTarget?.ActiveDropHint = null;
        dropTarget = entry;
        dropTarget?.ActiveDropHint = payload is null ? null : entry!.DropHint!(payload);
    }

    private static IReadOnlyList<NavigationAction> ActionsOf(object? node) => node switch
    {
        NavigationEntry entry => entry.Actions,
        NavigationSection section => section.Actions,
        _ => [],
    };

    // The menu is built for what was clicked, so entries without actions open none.
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is not { } node || ActionsOf(node) is not { Count: > 0 } actions)
        {
            return;
        }

        var menu = new ContextMenu
        {
            ItemsSource = actions.Select(action => new MenuItem
            {
                Header = action.Label,
                Command = action.Command,
                InputGesture = action.Key is { } key ? new KeyGesture(key) : null,
            }).ToList(),
        };
        menu.Open((Control)e.Source);
        e.Handled = true;
    }
}
