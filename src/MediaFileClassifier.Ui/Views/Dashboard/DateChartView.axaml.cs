using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.Dashboard;

namespace MediaFileClassifier.Ui.Views.Dashboard;

/// <summary>
/// The chart by year or month (MFC-868). It is one Tab stop: Left and Right move between the bars, Home and End jump.
/// </summary>
public sealed partial class DateChartView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DateChartView"/> class.
    /// </summary>
    public DateChartView()
    {
        InitializeComponent();
        BarList.AddHandler(KeyDownEvent, OnBarKeyDown);
        BarList.AddHandler(GotFocusEvent, OnBarFocused);
        BarList.AddHandler(LostFocusEvent, OnBarLeft);
    }

    private static DateChartBar? BarOf(object? source) => (source as Button)?.DataContext as DateChartBar;

    private void OnBarKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not DateChartViewModel model || e.KeyModifiers != KeyModifiers.None || BarOf(e.Source) is not { } current)
        {
            return;
        }

        var index = model.Bars.IndexOf(current);
        int? next = e.Key switch
        {
            Key.Left => index - 1,
            Key.Right => index + 1,
            Key.Home => 0,
            Key.End => model.Bars.Count - 1,
            _ => null,
        };
        if (next is not { } target)
        {
            return;
        }

        // Handled at the ends too, so that the page doesn't move the focus elsewhere or scroll.
        e.Handled = true;
        if (target >= 0 && target < model.Bars.Count)
        {
            model.MakeCurrent(model.Bars[target]);
            BarList.ContainerFromIndex(target)?.GetVisualDescendants().OfType<Button>().FirstOrDefault()?.Focus(NavigationMethod.Directional);
        }
    }

    // Focus from the keyboard shows what hovering shows.
    private void OnBarFocused(object? sender, FocusChangedEventArgs e)
    {
        if (DataContext is DateChartViewModel model && e.Source is Button button && BarOf(button) is { } bar)
        {
            model.MakeCurrent(bar);
            if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
            {
                ToolTip.SetIsOpen(button, true);
            }
        }
    }

    private void OnBarLeft(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button button)
        {
            ToolTip.SetIsOpen(button, false);
        }
    }
}
