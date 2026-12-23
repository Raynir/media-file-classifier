using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.Import;

namespace MediaFileClassifier.Ui.Views.Import;

/// <summary>The Report page of the last metadata import.</summary>
public partial class ImportReportView : UserControl
{
    private ImportReportViewModel? page;

    /// <summary>Initializes a new instance of the <see cref="ImportReportView"/> class.</summary>
    public ImportReportView()
    {
        InitializeComponent();
        Tabs.AddHandler(GotFocusEvent, OnTabsGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // The selected tab has the focus on open (design section 9), once the counts have picked it.
        Dispatcher.UIThread.Post(() => (Tabs.SelectedItem as TabItem)?.Focus(NavigationMethod.Tab), DispatcherPriority.Background);
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (page is not null)
        {
            page.PropertyChanged -= OnPagePropertyChanged;
        }

        page = DataContext as ImportReportViewModel;
        if (page is not null)
        {
            page.PropertyChanged += OnPagePropertyChanged;
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        // Ctrl+F goes to the current tab's filter.
        if (!e.Handled && e is { Key: Key.F, KeyModifiers: KeyModifiers.Control }
            && (Tabs.SelectedItem as TabItem)?.Content is Control tab
            && (tab.FindControl<Control>("SearchBox") ?? tab.FindControl<Control>("FilterBox") ?? tab.FindControl<Control>("ChangedRadio")) is { } filter)
        {
            e.Handled = filter.Focus(NavigationMethod.Tab);
        }
    }

    // The tabs are disabled while an action runs, which leaves the focus on nothing. It goes back to the selected tab,
    // unless the action or the user put it somewhere else meanwhile.
    private void OnPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ImportReportViewModel.IsBusy) || page is not { IsBusy: false })
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (TopLevel.GetTopLevel(this) is { } top && top.FocusManager?.GetFocusedElement() is null)
                {
                    (Tabs.SelectedItem as TabItem)?.Focus(NavigationMethod.Tab);
                }
            },
            DispatcherPriority.Background);
    }

    // The TabControl remembers what has the focus, a row of the tab's list too, as the one stop of its tab strip: Tab
    // would then go from the buttons above straight back to that row, past the tabs. The strip's stop stays the tab.
    private void OnTabsGotFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not TabItem && Tabs.SelectedIndex >= 0 && Tabs.ContainerFromIndex(Tabs.SelectedIndex) is TabItem tab
            && tab.GetVisualParent() is InputElement strip)
        {
            KeyboardNavigation.SetTabOnceActiveElement(Tabs, tab);
            KeyboardNavigation.SetTabOnceActiveElement(strip, tab);
        }
    }
}
