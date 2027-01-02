using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MediaFileClassifier.Ui.ViewModels.Import;

namespace MediaFileClassifier.Ui.Views.Import;

/// <summary>The Needs review tab of the Report page.</summary>
public partial class ReviewTabView : UserControl
{
    /// <summary>Initializes a new instance of the <see cref="ReviewTabView"/> class.</summary>
    public ReviewTabView()
    {
        InitializeComponent();
        List.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        // The view model outlives the view, so it mustn't keep it.
        List.DetachedFromVisualTree += (_, _) =>
        {
            if (DataContext is ReviewTabViewModel tab)
            {
                tab.FocusedRow = null;
            }
        };
        List.GotFocus += (_, _) =>
        {
            if (DataContext is ReviewTabViewModel tab)
            {
                tab.FocusedRow = () => ReportRowKeys.RowOf(TopLevel.GetTopLevel(List)?.FocusManager?.GetFocusedElement())?.DataContext as ReviewRowViewModel;
            }
        };
        ReportRowKeys.Attach(List);
        ReportListPlace.Attach(this, List);
    }

    // Space and Enter act only from the row, as its buttons keep them. M and S are commands in the keymap (D1501).
    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || ReportRowKeys.RowOf(e.Source) is not { DataContext: ReviewRowViewModel row } item
            || e.Source != item)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                row.IsMerge = true;
                break;
            case Key.Space when DataContext is ReviewTabViewModel tab:
                tab.OpenCommand.Execute(row);
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
