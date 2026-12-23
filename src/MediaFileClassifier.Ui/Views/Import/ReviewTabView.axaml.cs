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
        ReportRowKeys.Attach(List);
        ReportListPlace.Attach(this, List);
    }

    // M and S decide the row also from one of its buttons; Space and Enter only from the row, as the buttons keep them.
    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || ReportRowKeys.RowOf(e.Source) is not { DataContext: ReviewRowViewModel row } item
            || (e.Source != item && e.Key is not (Key.M or Key.S)))
        {
            return;
        }

        switch (e.Key)
        {
            case Key.M or Key.Enter:
                row.IsMerge = true;
                break;
            case Key.S:
                row.IsSkip = true;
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
