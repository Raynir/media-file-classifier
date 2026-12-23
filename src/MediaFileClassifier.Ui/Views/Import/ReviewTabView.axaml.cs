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
    }

    // Only while the row itself has the focus: its buttons keep Space and Enter.
    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Source is not ListBoxItem { DataContext: ReviewRowViewModel row })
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
