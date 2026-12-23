using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MediaFileClassifier.Ui.ViewModels.Import;

namespace MediaFileClassifier.Ui.Views.Import;

/// <summary>The Unmatched tab of the Report page.</summary>
public partial class UnmatchedTabView : UserControl
{
    /// <summary>Initializes a new instance of the <see cref="UnmatchedTabView"/> class.</summary>
    public UnmatchedTabView()
    {
        InitializeComponent();
        List.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        ReportRowKeys.Attach(List);
        ReportListPlace.Attach(this, List);
    }

    // Enter on a skipped row reviews it again.
    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is UnmatchedTabViewModel tab && e.Source is ListBoxItem { DataContext: UnmatchedRowViewModel { IsSkipped: true } row })
        {
            tab.ReviewAgainCommand.Execute(row);
            e.Handled = true;
        }
    }
}
