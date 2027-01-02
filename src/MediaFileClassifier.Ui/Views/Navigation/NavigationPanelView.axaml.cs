using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Navigation;

namespace MediaFileClassifier.Ui.Views.Navigation;

/// <summary>
/// The navigation panel: the sections as a tree when expanded, the icon rail when collapsed. Dropping on the window imports
/// files and folders (E03-S06). An entry or a section header can have a context menu and keys (E11-S02).
/// </summary>
public partial class NavigationPanelView : UserControl
{
    // A collection that is dragged within the tree is moved (E11-S04-T02, D707); how far the pointer must move to start.
    private const double DragDistance = 6;
    private static readonly TimeSpan ExpandDelay = TimeSpan.FromMilliseconds(600);

    private NavigationEntry? dropTarget;
    private object? collectionTarget;
    private DispatcherTimer? expandTimer;
    private PointerPressedEventArgs? dragTrigger;
    private NavigationEntry? dragEntry;
    private Point dragOrigin;

    /// <summary>
    /// Initializes a new instance of the <see cref="NavigationPanelView"/> class.
    /// </summary>
    public NavigationPanelView()
    {
        InitializeComponent();

        // Media items dragged from the grid (E11-S02-T03): a collection takes them, nothing else does. Files from
        // Explorer are left to the window's drop.
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) =>
        {
            SetDropTarget(null, null);
            ShowCollectionTarget(null, null);
        });
        AddHandler(DragDrop.DropEvent, OnDrop);

        // Tunnelling, so the tree's own selection handling doesn't hide the press from the drag.
        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, _) => dragEntry = null, RoutingStrategies.Tunnel);

        // Before the tree's own arrow keys, which stop at a row that can't take the focus (MFC-1265).
        Tree.AddHandler(KeyDownEvent, OnTreeKeyDown, RoutingStrategies.Tunnel);
    }

    // Up and Down step over a hint row, such as "No collections yet"; any other move is the tree's.
    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down) || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        // The rows in the order they're shown.
        var rows = Tree.GetVisualDescendants().OfType<TreeViewItem>().Where(row => row.IsEffectivelyVisible).ToList();
        var from = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        var at = from is null ? -1 : rows.IndexOf(from);
        var step = e.Key == Key.Down ? 1 : -1;
        var next = at + step;
        if (at < 0 || next < 0 || next >= rows.Count || rows[next].DataContext is not NavigationNode { IsInteractive: false })
        {
            return;
        }

        while (next >= 0 && next < rows.Count && rows[next].DataContext is NavigationNode { IsInteractive: false })
        {
            next += step;
        }

        if (next >= 0 && next < rows.Count)
        {
            Tree.SelectedItem = rows[next].DataContext;
            rows[next].Focus(NavigationMethod.Directional);
        }

        e.Handled = true;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        dragEntry = null;
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            && (e.Source as StyledElement)?.DataContext is NavigationEntry { CollectionId: not null } entry)
        {
            dragEntry = entry;
            dragTrigger = e;
            dragOrigin = e.GetPosition(this);
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (dragEntry is not { CollectionId: { } id } entry || dragTrigger is not { } trigger)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            dragEntry = null;
            return;
        }

        var offset = e.GetPosition(this) - dragOrigin;
        if (Math.Abs(offset.X) < DragDistance && Math.Abs(offset.Y) < DragDistance)
        {
            return;
        }

        dragEntry = null;
        _ = DragCollectionAsync(trigger, new CollectionDragPayload(id, entry.Label));
    }

    private static async Task DragCollectionAsync(PointerPressedEventArgs trigger, CollectionDragPayload payload)
    {
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(CollectionDragPayload.Format, "collection"));
        CollectionDragPayload.Current = payload;
        try
        {
            await DragDrop.DoDragDropAsync(trigger, data, DragDropEffects.Move);
        }
        finally
        {
            CollectionDragPayload.Current = null;
        }
    }

    private CollectionDropHint RuleOf(object? target, CollectionDragPayload payload) => target switch
    {
        NavigationEntry { CollectionDropRule: { } rule } => rule(payload),
        NavigationSection { CollectionDropRule: { } rule } => rule(payload),
        _ => new CollectionDropHint(false, string.Empty),
    };

    // Shows what the drop of a collection would do on the row or header under the pointer: the outline when it is allowed, the
    // reason when it isn't, and nothing when it would change nothing. A collapsed parent opens after a moment (D707).
    private void ShowCollectionTarget(object? target, CollectionDragPayload? payload)
    {
        var hint = payload is null ? new CollectionDropHint(false, string.Empty) : RuleOf(target, payload);
        if (!ReferenceEquals(target, collectionTarget))
        {
            SetCollectionHint(collectionTarget, null, isAllowed: true);
            collectionTarget = target;
            expandTimer?.Stop();
            if (target is NavigationEntry { Children.Count: > 0, IsExpanded: false } entry && hint.IsAllowed)
            {
                expandTimer ??= new DispatcherTimer { Interval = ExpandDelay };
                expandTimer.Tick -= OnExpandTimer;
                expandTimer.Tick += OnExpandTimer;
                expandTimer.Start();
            }
        }

        SetCollectionHint(target, string.IsNullOrEmpty(hint.Text) ? null : hint.Text, hint.IsAllowed);
    }

    private void OnExpandTimer(object? sender, EventArgs e)
    {
        expandTimer?.Stop();
        if (collectionTarget is NavigationEntry entry)
        {
            entry.IsExpanded = true;
        }
    }

    private static void SetCollectionHint(object? target, string? text, bool isAllowed)
    {
        switch (target)
        {
            case NavigationEntry entry:
                entry.IsDropRefused = !isAllowed;
                entry.ActiveDropHint = text;
                break;
            case NavigationSection section:
                section.ActiveDropHint = isAllowed ? text : null;
                break;
        }
    }

    // The panel scrolls near its top and bottom edge while a collection or items are dragged over it, so entries below the fold
    // can be reached (MFC-1101, D702).
    private void ScrollForDrag(DragEventArgs e)
    {
        var scroller = Tree.IsVisible ? Tree.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() : RailScroller;
        if (scroller is not null)
        {
            DragAutoScroll.Apply(scroller, e.GetPosition(scroller).Y);
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if ((e.DataTransfer.Contains(CollectionDragPayload.Format) && CollectionDragPayload.Current is not null)
            || (e.DataTransfer.Contains(ItemDragPayload.Format) && ItemDragPayload.Current is not null))
        {
            ScrollForDrag(e);
        }

        if (e.DataTransfer.Contains(CollectionDragPayload.Format) && CollectionDragPayload.Current is { } moving)
        {
            var over = (e.Source as StyledElement)?.DataContext;
            ShowCollectionTarget(over, moving);
            e.DragEffects = RuleOf(over, moving).IsAllowed ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
            return;
        }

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
        if (e.DataTransfer.Contains(CollectionDragPayload.Format) && CollectionDragPayload.Current is { } moving)
        {
            e.Handled = true;
            var over = (e.Source as StyledElement)?.DataContext;
            var moveDrop = RuleOf(over, moving).IsAllowed
                ? (over as NavigationEntry)?.DropCollection ?? (over as NavigationSection)?.DropCollection
                : null;
            ShowCollectionTarget(null, null);
            if (moveDrop is not null)
            {
                Dispatcher.UIThread.Post(() => _ = moveDrop(moving));
            }

            return;
        }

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

        var items = new List<Control>();
        foreach (var action in actions)
        {
            if (action.StartsGroup)
            {
                items.Add(new Separator());
            }

            items.Add(new MenuItem
            {
                Header = action.Label,
                Command = action.Command,
                InputGesture = action.Key is { } key ? new KeyGesture(key) : null,
            });
        }

        var menu = new ContextMenu { ItemsSource = items };
        menu.Open((Control)e.Source);
        e.Handled = true;
    }
}
