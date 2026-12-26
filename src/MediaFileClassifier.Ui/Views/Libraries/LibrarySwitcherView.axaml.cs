using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.Libraries;

namespace MediaFileClassifier.Ui.Views.Libraries;

/// <summary>
/// The library switcher (E02-S08): places the list by what's visible and handles its keys.
/// </summary>
public partial class LibrarySwitcherView : UserControl
{
    // How often the focus is tried again while the popup's window and its rows aren't ready yet.
    private const int FocusAttempts = 20;

    private LibrarySwitcherViewModel? viewModel;
    private bool focusPending;
    private int focusAttempts;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibrarySwitcherView"/> class.
    /// </summary>
    public LibrarySwitcherView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as LibrarySwitcherViewModel);
        ListPopup.Closed += (_, _) => viewModel?.IsListOpen = false;
        ListBorder.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        Libraries.AddHandler(TappedEvent, OnRowTapped);
        ListBorder.AddHandler(ContextRequestedEvent, OnContextRequested);
        SwitcherButton.AddHandler(KeyDownEvent, OnButtonKeyDown, RoutingStrategies.Tunnel);
        RailButton.AddHandler(KeyDownEvent, OnButtonKeyDown, RoutingStrategies.Tunnel);
    }

    private static LibrarySwitcherRowViewModel? RowOf(object? source) =>
        (source as Control)?.DataContext as LibrarySwitcherRowViewModel;

    private void Attach(LibrarySwitcherViewModel? model)
    {
        viewModel?.PropertyChanged -= OnViewModelChanged;
        viewModel?.Rows.CollectionChanged -= OnRowsChanged;
        viewModel = model;
        viewModel?.PropertyChanged += OnViewModelChanged;
        viewModel?.Rows.CollectionChanged += OnRowsChanged;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LibrarySwitcherViewModel.IsListOpen) || viewModel is null)
        {
            return;
        }

        if (viewModel.IsListOpen)
        {
            Place();
            focusPending = true;
            focusAttempts = 0;
            ListPopup.IsOpen = true;

            // The rows may be there already: the first read doesn't wait for anything.
            Dispatcher.UIThread.Post(FocusStart, DispatcherPriority.Loaded);
        }
        else
        {
            var hadFocus = ListBorder.IsKeyboardFocusWithin;
            ListPopup.IsOpen = false;
            if (hadFocus)
            {
                (RailButton.IsEffectivelyVisible ? RailButton : SwitcherButton).Focus(NavigationMethod.Tab);
            }
        }
    }

    // From the button or the rail icon; with the panel hidden, under the menu bar.
    private void Place()
    {
        if (RailButton.IsEffectivelyVisible)
        {
            (ListPopup.PlacementTarget, ListPopup.Placement) = (RailButton, PlacementMode.RightEdgeAlignedTop);
        }
        else if (SwitcherButton.IsEffectivelyVisible)
        {
            (ListPopup.PlacementTarget, ListPopup.Placement) = (SwitcherButton, PlacementMode.BottomEdgeAlignedLeft);
        }
        else
        {
            var menu = TopLevel.GetTopLevel(this)?.GetVisualDescendants().OfType<Menu>().FirstOrDefault();
            (ListPopup.PlacementTarget, ListPopup.Placement) = (menu, PlacementMode.BottomEdgeAlignedLeft);
        }
    }

    private void OnRowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (focusPending && viewModel is { Rows.Count: > 0 })
        {
            // Once the rows of the first read are all added and laid out.
            Dispatcher.UIThread.Post(FocusStart, DispatcherPriority.Loaded);
        }
    }

    private void FocusStart()
    {
        if (!focusPending || viewModel is not { Rows.Count: > 0 } model)
        {
            return;
        }

        // The row after the open library, or the open one when it's alone.
        var index = model.Rows.Count > 1 && model.Rows[0].IsOpen ? 1 : 0;
        Libraries.UpdateLayout();
        Libraries.SelectedIndex = index;
        if (Libraries.ContainerFromIndex(index) is { } row && row.Focus(NavigationMethod.Directional))
        {
            focusPending = false;
        }
        else if (++focusAttempts < FocusAttempts)
        {
            Dispatcher.UIThread.Post(FocusStart, DispatcherPriority.Background);
        }
    }

    private void OnButtonKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.Alt)
        {
            viewModel?.OpenList();
            e.Handled = true;
        }
    }

    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        // Not a tap on one of the row's buttons.
        if (e.Source is Control source
            && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && RowOf(source) is { } row)
        {
            _ = viewModel?.OpenAsync(row);
        }
    }

    // Handled for the whole list, so the navigation panel's own context menu never opens over it.
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is Control source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } item)
        {
            ShowMenu(item);
        }

        e.Handled = true;
    }

    private static Button? MenuButton(ListBoxItem item) =>
        item.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Classes.Contains("RowMenu"));

    private static void ShowMenu(ListBoxItem item)
    {
        if (MenuButton(item) is { Flyout: { } flyout } button)
        {
            flyout.ShowAt(button);
        }
    }

    // A closed menu doesn't always give the focus back, and without it Esc and the arrows do nothing.
    private void OnRowMenuClosed(object? sender, EventArgs e)
    {
        var item = (sender as FlyoutBase)?.Target?.FindAncestorOfType<ListBoxItem>();
        Dispatcher.UIThread.Post(
            () =>
            {
                if (viewModel is not { IsListOpen: true })
                {
                    return;
                }

                // The row may be gone, such as after Remove from list.
                var row = item is { IsEffectivelyVisible: true }
                    ? item
                    : Libraries.ContainerFromIndex(Math.Max(Libraries.SelectedIndex, 0));
                row?.Focus(NavigationMethod.Directional);
            },
            DispatcherPriority.Background);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            viewModel?.IsListOpen = false;
            e.Handled = true;
            return;
        }

        var focused = TopLevel.GetTopLevel(e.Source as Control)?.FocusManager?.GetFocusedElement() as Control;
        if (focused?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } item)
        {
            return;
        }

        var onRow = ReferenceEquals(focused, item);
        switch (e.Key)
        {
            case Key.Enter or Key.Space when onRow && RowOf(item) is { } row:
                _ = viewModel?.OpenAsync(row);
                break;
            case Key.Apps:
            case Key.F10 when e.KeyModifiers == KeyModifiers.Shift:
                ShowMenu(item);
                break;
            case Key.Right when onRow:
                MenuButton(item)?.Focus(NavigationMethod.Tab);
                break;
            case Key.Left when !onRow:
                item.Focus(NavigationMethod.Directional);
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
