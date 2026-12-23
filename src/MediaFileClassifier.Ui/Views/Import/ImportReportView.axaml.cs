using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace MediaFileClassifier.Ui.Views.Import;

/// <summary>The Report page of the last metadata import.</summary>
public partial class ImportReportView : UserControl
{
    /// <summary>Initializes a new instance of the <see cref="ImportReportView"/> class.</summary>
    public ImportReportView() => InitializeComponent();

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
}
