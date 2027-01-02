using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.Views.Notifications;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using System.ComponentModel;

namespace MediaFileClassifier.Ui.Views;

/// <summary>
/// The app shell: menu, navigation, content and details. <see cref="MainWindow"/> hosts it on desktop, and
/// single-view platforms such as Android show it directly (E20). Files and folders dropped on it are imported (E03-S06).
/// </summary>
public partial class MainView : UserControl
{
    private const double PanelWidth = 400;
    private const double NarrowPanelBelow = 480;
    private const double PanelMaxHeightShare = 0.7;
    private const double PanelGap = 8;
    private const double ToastWidth = 360;

    /// <summary>
    /// Gets the page's bottom button bars on screen, which the toasts stay above. <see cref="ToastFloor"/> fills it.
    /// </summary>
    internal HashSet<Control> ButtonBars { get; } = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="MainView"/> class.
    /// </summary>
    public MainView()
    {
        InitializeComponent();
        MainMenu.AddHandler(MenuItem.ClickEvent, OnMainMenuClick, handledEventsToo: true);
        SizeChanged += (_, _) => PlaceNotificationPanel();
        LayoutUpdated += (_, _) => RaiseToasts();
        StatusBarHost.SizeChanged += (_, _) => PlaceNotificationPanel();
        StatusBarHost.PropertyChanged += (_, e) => PlaceAgainWhenShown(e);
        NotificationPanel.PropertyChanged += (_, e) => PlaceAgainWhenShown(e);

        // Commands are enabled by context (selection, library, undo history): refresh when a menu opens.
        this.FindControl<Menu>("MainMenu")?.AddHandler(
            MenuItem.SubmenuOpenedEvent,
            (_, _) => (DataContext as MainWindowViewModel)?.Menu.RefreshCommands());

        // Handled events too: the search bar takes drops for itself (search by image), and the overlay must hide then.
        AddHandler(DragDrop.DragOverEvent, OnDragOver, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnDrop, handledEventsToo: true);
    }

    // The drawer takes at most the window's width less this, so the scrim stays there to click.
    private const double DrawerGutter = 48;

    // The main areas in F6 order (E16-S03): navigation, toolbar, browser, details, status bar.
    private static readonly string[] AreaNames = ["NavigationHost", "ToolbarArea", "BrowserArea", "DetailsHost", "StatusBarHost"];

    private readonly Control?[] lastFocused = new Control?[AreaNames.Length];

    private TopLevel? windowWithHandler;
    private ShellLayout? observedLayout;
    private Control? drawerOpener;
    private bool wasDrawerOpen;

    private DropImportViewModel? Drops => (DataContext as MainWindowViewModel)?.Drops;

    private ShellLayout? Layout => (DataContext as MainWindowViewModel)?.Layout;

    /// <inheritdoc />
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Layout?.UpdateWidth(e.NewSize.Width);
        foreach (var host in new[] { this.FindControl<Panel>("NavigationHost"), this.FindControl<Panel>("DetailsHost") })
        {
            if (host is not null)
            {
                host.MaxWidth = Math.Max(0, e.NewSize.Width - DrawerGutter);
            }
        }
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Layout?.UpdateWidth(Bounds.Width);
        ObserveLayout(Layout);
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // On the window, so Escape works wherever the focus is, also when it's on the window itself.
        windowWithHandler = TopLevel.GetTopLevel(this);
        windowWithHandler?.AddHandler(KeyDownEvent, OnWindowKeyDown);
        windowWithHandler?.AddHandler(GotFocusEvent, OnWindowGotFocus);
        windowWithHandler?.AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel);
        if (windowWithHandler is not null)
        {
            windowWithHandler.PropertyChanged += OnWindowPropertyChanged;
        }
        ObserveLayout(Layout);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        windowWithHandler?.RemoveHandler(KeyDownEvent, OnWindowKeyDown);
        windowWithHandler?.RemoveHandler(GotFocusEvent, OnWindowGotFocus);
        windowWithHandler?.RemoveHandler(PointerPressedEvent, OnWindowPointerPressed);
        if (windowWithHandler is not null)
        {
            windowWithHandler.PropertyChanged -= OnWindowPropertyChanged;
        }
        ObserveLayout(null);
        windowWithHandler = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // F6 and Shift+F6 move the focus between the main areas (E16-S03).
        if (!e.Handled && e.Key == Key.F6 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift
            && (DataContext as MainWindowViewModel)?.Shortcuts.State.IsOpen != true)
        {
            e.Handled = CycleAreas(e.KeyModifiers == KeyModifiers.Shift);
            return;
        }

        // Escape closes the notification panel (E15-S02) when the focus isn't in it.
        if (!e.Handled && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None
            && (DataContext as MainWindowViewModel)?.NotificationPanel?.State is { IsOpen: true } panel)
        {
            panel.IsOpen = false;
            e.Handled = true;
            return;
        }

        // Escape closes an open drawer (E13-S07), unless something inside, such as a menu or the search box, took it.
        if (!e.Handled && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && Layout is { IsAnyDrawerOpen: true } layout)
        {
            layout.CloseDrawers();
            e.Handled = true;
        }
    }

    // A click outside the notification panel closes it and still does its own work. The toasts beside it, the bell,
    // and the main menu, which toggle it too, count as the panel's.
    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (NotificationPanel.IsVisible && e.Source is Visual source
            && !source.GetSelfAndVisualAncestors().Any(node => node == NotificationPanel || node == ToastHost || node == MainMenu || node is NotificationBellView))
        {
            NotificationPanel.CloseByClick();
        }
    }

    // Any other command of the main menu is a click elsewhere.
    private void OnMainMenuClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is MenuItem { ItemCount: 0, DataContext: not AppCommand { Id: NotificationCommands.Toggle } }
            && (DataContext as MainWindowViewModel)?.NotificationPanel?.State is { } panel)
        {
            panel.IsOpen = false;
        }
    }

    // Hidden in the tray or minimized, nobody sees the panel: what arrives then stays unread (E15-S02).
    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        var gone = (e.Property == IsVisibleProperty && e.NewValue is false)
            || (e.Property == Window.WindowStateProperty && e.NewValue is WindowState.Minimized);
        if (gone && (DataContext as MainWindowViewModel)?.NotificationPanel?.State is { } panel)
        {
            panel.IsOpen = false;
        }
    }

    // Sizes the notification panel by the window, and moves the toasts to its left while it is open.
    private void PlaceNotificationPanel()
    {
        var width = Bounds.Width;
        if (width <= 0)
        {
            return;
        }

        var isNarrow = width < NarrowPanelBelow;
        var panelWidth = isNarrow ? width : PanelWidth;
        var edge = isNarrow ? 0 : PanelGap;
        var statusBar = StatusBarHost.IsVisible ? StatusBarHost.Bounds.Height : 0;
        NotificationPanel.Width = panelWidth;
        NotificationPanel.MaxHeight = Bounds.Height * PanelMaxHeightShare;
        NotificationPanel.Margin = new Thickness(0, 0, edge, statusBar + (statusBar > 0 ? PanelGap / 2 : PanelGap));

        var open = NotificationPanel.IsVisible;
        ToastArea.Margin = new Thickness(0, 0, open ? panelWidth + edge : 0, ToastArea.Margin.Bottom);

        // The toasts' own right margin stays between them and the panel.
        ToastHost.Width = open ? Math.Clamp(width - panelWidth - edge - (2 * PanelGap) - ToastHost.Margin.Right, 0, ToastWidth) : ToastWidth;
    }

    // The toasts stand above a page's bottom buttons (D1475): the highest bar under them sets how high.
    private void RaiseToasts()
    {
        var margin = ToastArea.Margin;
        var right = Bounds.Width - margin.Right - ToastHost.Margin.Right;
        var left = right - ToastHost.Width;
        var lift = 0d;
        foreach (var bar in ButtonBars)
        {
            if (bar.IsEffectivelyVisible && bar.Bounds.Height > 0 && bar.TranslatePoint(default, this) is { } top
                && top.X < right && top.X + bar.Bounds.Width > left)
            {
                lift = Math.Max(lift, Bounds.Height - top.Y + PanelGap - ToastHost.Margin.Bottom);
            }
        }

        // Never above the middle of the window, and left alone unless it moved: a new margin lays out again.
        lift = Math.Round(Math.Min(lift, Bounds.Height / 2));
        if (Math.Abs(lift - margin.Bottom) >= 1)
        {
            ToastArea.Margin = new Thickness(0, 0, margin.Right, lift);
        }
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        Layout?.CloseDrawers();
        e.Handled = true;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (Drops is not { } drops)
        {
            return;
        }

        var accepts = drops.CanAccept && e.DataTransfer.Contains(DataFormat.File);
        if (e.Handled)
        {
            // Something below, such as the search bar, wants this drop.
            drops.IsDragActive = false;
            return;
        }

        drops.IsDragActive = accepts;
        e.DragEffects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        if (Drops is { } drops)
        {
            drops.IsDragActive = false;
        }
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (Drops is not { } drops)
        {
            return;
        }

        drops.IsDragActive = false;
        if (e.Handled || !drops.CanAccept)
        {
            return;
        }

        e.Handled = true;
        List<DroppedPath> paths =
        [
            .. (e.DataTransfer.TryGetFiles() ?? [])
                .Select(item => item.TryGetLocalPath() is { } path ? new DroppedPath(path, item is IStorageFolder) : (DroppedPath?)null)
                .OfType<DroppedPath>(),
        ];

        // After the drop completes: a modal dialog inside the drop callback would block the app the items came from.
        Dispatcher.UIThread.Post(() => _ = drops.DropAsync(paths));
    }

    private void PlaceAgainWhenShown(AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty)
        {
            PlaceNotificationPanel();
        }
    }

    private static bool CanFocus(InputElement element)
        => element.Focusable && element.IsTabStop && element.IsEffectivelyVisible && element.IsEffectivelyEnabled;

    private static InputElement? FirstFocusable(Control area)
        => area.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(CanFocus);

    private int? AreaOf(Visual? visual)
    {
        for (var node = visual; node is not null; node = node.GetVisualParent())
        {
            var index = Array.FindIndex(AreaNames, name => name == (node as Control)?.Name);
            if (index >= 0)
            {
                return index;
            }
        }

        return null;
    }

    private bool CycleAreas(bool backwards)
    {
        var areas = AreaNames.Select(name => this.FindControl<Control>(name)).ToArray();

        // While a drawer is open the focus stays in it, so only that drawer is in the cycle (E16-S03).
        int? drawer = Layout switch
        {
            { IsAnyDrawerOpen: false } or null => (int?)null,
            { Navigation: { IsDrawer: true, IsDrawerOpen: true } } => 0,
            _ => 3,
        };
        var available = areas
            .Select((area, index) => area is { IsEffectivelyVisible: true } && (drawer is null || drawer == index) && FirstFocusable(area) is not null)
            .ToArray();
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        if (FocusCycle.Next(available, AreaOf(focused), backwards) is not { } next)
        {
            return false;
        }

        var target = lastFocused[next] is { } last && last.IsAttachedToVisualTree() && CanFocus(last) && AreaOf(last) == next
            ? last
            : FirstFocusable(areas[next]!);
        return target?.Focus(NavigationMethod.Tab) ?? false;
    }

    private void OnWindowGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is Control control && AreaOf(control) is { } area)
        {
            lastFocused[area] = control;
        }
    }

    private void ObserveLayout(ShellLayout? layout)
    {
        if (observedLayout == layout)
        {
            return;
        }

        if (observedLayout is not null)
        {
            observedLayout.PropertyChanged -= OnLayoutPropertyChanged;
            observedLayout.Navigation.PropertyChanged -= OnLayoutPropertyChanged;
            observedLayout.Details.PropertyChanged -= OnLayoutPropertyChanged;
        }

        observedLayout = layout;
        if (layout is not null)
        {
            layout.PropertyChanged += OnLayoutPropertyChanged;
            layout.Navigation.PropertyChanged += OnLayoutPropertyChanged;
            layout.Details.PropertyChanged += OnLayoutPropertyChanged;
        }
    }

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A drawer opens or closes, or one replaces the other (E16-S03).
        if (e.PropertyName is not (nameof(ShellLayout.IsAnyDrawerOpen) or nameof(SidePanel.IsDrawerOpen)) || Layout is not { } layout)
        {
            return;
        }

        if (layout.IsAnyDrawerOpen)
        {
            // Opens: remember where the focus was, and move it into the drawer, which then keeps Tab inside.
            drawerOpener ??= TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
            var name = layout.Navigation is { IsDrawer: true, IsDrawerOpen: true } ? "NavigationHost" : "DetailsHost";
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (this.FindControl<Control>(name) is { IsEffectivelyVisible: true } host)
                    {
                        FirstFocusable(host)?.Focus(NavigationMethod.Tab);
                    }
                },
                DispatcherPriority.Loaded);
        }
        else if (wasDrawerOpen)
        {
            // Closes: the focus goes back to where it came from, or to the browser when that is gone or was nowhere.
            var opener = drawerOpener;
            drawerOpener = null;
            Dispatcher.UIThread.Post(
                () =>
                {
                    var target = opener is not null && opener.IsAttachedToVisualTree() && CanFocus(opener)
                        ? opener
                        : FirstFocusable(this.FindControl<Control>("BrowserArea")!);
                    target?.Focus(NavigationMethod.Tab);
                },
                DispatcherPriority.Loaded);
        }

        wasDrawerOpen = layout.IsAnyDrawerOpen;
    }
}
