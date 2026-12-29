using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Ui.ViewModels.Details;

namespace MediaFileClassifier.Ui.Views.Details;

/// <summary>
/// The details panel's History tab (E07-S07): see <c>HistoryTabViewModel</c>. The list is one tab stop: Up and Down move
/// between changes, Right and Left open and close one, and Tab goes through the focused change's buttons.
/// </summary>
public sealed partial class HistoryTabView : UserControl
{
    // A value longer than this may not fit its two lines, so it gets a tab stop to open it with.
    private const int LongValue = 60;

    private const double LoadAhead = 300;

    private HistoryTabViewModel? model;
    private Flyout? flyout;
    private Button? asking;

    /// <summary>
    /// Initializes a new instance of the <see cref="HistoryTabView"/> class.
    /// </summary>
    public HistoryTabView()
    {
        InitializeComponent();
        Changes.AddHandler(Button.ClickEvent, OnClick);
        Changes.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Changes.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrolled);
        Changes.AddHandler(LoadedEvent, (_, e) => SetTabStop(e.Source as Control), RoutingStrategies.Bubble, handledEventsToo: true);
        Changes.ContainerPrepared += (_, e) => Dispatcher.UIThread.Post(() => SetTabStops(e.Container), DispatcherPriority.Loaded);
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (model is not null)
        {
            model.PropertyChanged -= OnModelChanged;
            model.Restored -= OnRestored;
        }

        model = DataContext as HistoryTabViewModel;
        if (model is not null)
        {
            model.PropertyChanged += OnModelChanged;
            model.Restored += OnRestored;
        }
    }

    private static void SetTabStops(Control container)
    {
        foreach (var control in container.GetVisualDescendants().OfType<ToggleButton>())
        {
            SetTabStop(control);
        }
    }

    private static void SetTabStop(Control? control)
    {
        if (control is ToggleButton { Classes: var classes } toggle && classes.Contains("HistoryValue"))
        {
            var text = (toggle.Content as TextBlock)?.Text;
            toggle.IsTabStop = text is not null && (text.Length > LongValue || text.Contains('\n'));
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HistoryTabViewModel.Popup))
        {
            ShowPopup();
        }
    }

    private void ShowPopup()
    {
        var popup = model?.Popup;
        if (popup is null || asking is null || !asking.IsAttachedToVisualTree())
        {
            flyout?.Hide();
            return;
        }

        if (flyout is { IsOpen: true, Content: HistoryRestoreView open })
        {
            // From the line about unsaved changes on to the question.
            open.DataContext = popup;
            Dispatcher.UIThread.Post(open.FocusCancel, DispatcherPriority.Loaded);
            return;
        }

        var button = asking;
        flyout = new Flyout { Content = new HistoryRestoreView { DataContext = popup }, Placement = PlacementMode.BottomEdgeAlignedRight };
        flyout.Closed += (_, _) => OnPopupClosed(button);

        // Attached, so the button is known to own an open popup (the UI smoke tool looks for it).
        FlyoutBase.SetAttachedFlyout(button, flyout);
        flyout.ShowAt(button);
    }

    private void OnPopupClosed(Button button)
    {
        // Light dismiss and Escape close it here; a confirmed restore has closed the model's popup already.
        if (model?.Popup is not null)
        {
            model.ClosePopup();
        }

        if (button.IsAttachedToVisualTree())
        {
            button.Focus(NavigationMethod.Tab);
        }
    }

    private void OnClick(object? sender, RoutedEventArgs e)
    {
        if (model is null || e.Source is not Button { DataContext: { } context } button)
        {
            return;
        }

        if (button.Classes.Contains("RestoreRow") && context is HistoryRowViewModel { Target: { } target }
            && button.FindAncestorOfType<ListBoxItem>()?.DataContext is HistoryChangeViewModel change)
        {
            Ask(button, change, target);
        }
        else if (button.Classes.Contains("RestoreAll") && context is HistoryChangeViewModel all)
        {
            Ask(button, all, HistoryRestoreTarget.All);
        }
    }

    private void Ask(Button button, HistoryChangeViewModel change, HistoryRestoreTarget target)
    {
        asking = button;
        _ = model!.AskAsync(change, target);
    }

    private void OnRestored(object? sender, EventArgs e) => Dispatcher.UIThread.Post(
        () =>
        {
            Changes.ScrollIntoView(0);
            Changes.ContainerFromIndex(0)?.Focus(NavigationMethod.Tab);
        },
        DispatcherPriority.Loaded);

    private void OnScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (model is not null && e.Source is ScrollViewer viewer && viewer.Extent.Height - viewer.Offset.Y - viewer.Viewport.Height < LoadAhead)
        {
            _ = model.LoadMoreAsync();
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (model is null || e.Source is not Control source)
        {
            return;
        }

        var container = source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>();
        if (container?.DataContext is not HistoryChangeViewModel change)
        {
            return;
        }

        if (e.Key == Key.Tab)
        {
            e.Handled = MoveWithin(container, source, (e.KeyModifiers & KeyModifiers.Shift) != 0);
        }
        else if (ReferenceEquals(source, container) && e.Key is Key.Right or Key.Left && e.KeyModifiers == KeyModifiers.None)
        {
            if (change.HasMore && change.IsOpen != (e.Key == Key.Right))
            {
                model.ToggleOpenCommand.Execute(change);
            }

            e.Handled = true;
        }
    }

    // Tab goes through this change's buttons in reading order, and then leaves the list.
    private bool MoveWithin(ListBoxItem container, Control source, bool back)
    {
        var stops = container.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.IsTabStop)
            .ToList();
        var at = source is Button current ? stops.IndexOf(current) : -1;
        var next = back ? at - 1 : at + 1;
        if (next >= 0 && next < stops.Count)
        {
            stops[next].Focus(NavigationMethod.Tab);
            return true;
        }

        if (back && at == 0)
        {
            container.Focus(NavigationMethod.Tab);
            return true;
        }

        if (!back && ChangeRetention.IsEffectivelyVisible)
        {
            ChangeRetention.Focus(NavigationMethod.Tab);
            return true;
        }

        if (back && this.FindAncestorOfType<TabControl>()?.ContainerFromIndex((int)Shell.DetailsTab.History) is { } tab)
        {
            tab.Focus(NavigationMethod.Tab);
            return true;
        }

        return false;
    }
}
