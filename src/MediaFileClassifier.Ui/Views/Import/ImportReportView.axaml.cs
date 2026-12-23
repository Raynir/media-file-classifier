using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MediaFileClassifier.Ui.Views.Import;

/// <summary>The Report page of the last metadata import.</summary>
public partial class ImportReportView : UserControl
{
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
