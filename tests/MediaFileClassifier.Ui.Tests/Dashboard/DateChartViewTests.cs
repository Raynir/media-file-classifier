using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Controls;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Dashboard;
using MediaFileClassifier.Ui.Views.Dashboard;
using MediaFileClassifier.UseCases.Libraries.GetItemsByDate;

namespace MediaFileClassifier.Ui.Tests.Dashboard;

/// <summary>
/// The chart by year or month: its bars, labels and keyboard (design sections 3.1 and 7).
/// </summary>
public sealed class DateChartViewTests
{
    private readonly List<ItemsByDateBar> opened = [];

    [Fact]
    public Task TheChart_IsOneTabStop_AndArrowsHomeAndEndMove() => TestApp.RunAsync(() =>
    {
        var window = Show(Years(2021, [1, 0, 3, 2]), out var view);
        var bars = Bars(view);
        Assert.Equal([true, false, false, false], bars.Select(bar => bar.IsTabStop));
        Assert.True(bars[0].Focus(NavigationMethod.Tab));
        Assert.True(ToolTip.GetIsOpen(bars[0]));

        Press(window, PhysicalKey.End);
        Assert.Equal(3, bars.FindIndex(bar => bar.IsFocused));
        Press(window, PhysicalKey.ArrowRight);
        Press(window, PhysicalKey.ArrowLeft);
        Assert.Equal(2, bars.FindIndex(bar => bar.IsFocused));
        Assert.Equal([false, false, true, false], bars.Select(bar => bar.IsTabStop));
        Assert.Equal("2023: 3 items. Opens them.", AutomationProperties.GetName(bars[2]));
        Press(window, PhysicalKey.Enter);
        Assert.Equal(new DateTime(2023, 1, 1), Assert.Single(opened).From);

        Press(window, PhysicalKey.Home);
        Assert.Equal(0, bars.FindIndex(bar => bar.IsFocused));
        window.Close();
    });

    [Fact]
    public Task ARefresh_KeepsTheBarsAndTheFocus() => TestApp.RunAsync(() =>
    {
        var window = Show(Years(2021, [1, 2]), out var view);
        var model = (DateChartViewModel)view.DataContext!;
        var bar = Bars(view)[1];
        Assert.True(bar.Focus());

        // A year before and after come in.
        model.Show(Years(2020, [4, 1, 9, 1]));
        Dispatcher.UIThread.RunJobs();

        Assert.Same(bar, Bars(view)[2]);
        Assert.True(bar.IsFocused);
        Assert.Equal(["", "", "9", ""], model.Bars.Select(item => item.Value));
        window.Close();
    });

    [Fact]
    public Task TheBars_AreAtMost48Wide_FromTheLeft_AndLabelsAreLeftOutEvenly() => TestApp.RunAsync(() =>
    {
        var window = Show(Years(2021, [1, 2, 3]), out var view);
        var bars = Bars(view);
        Assert.Equal([48.0, 48, 48], bars.Select(bar => bar.Bounds.Width));
        Assert.Equal(50, bars[1].FindAncestorOfType<ChartSlotsPanel>()!.Children[1].Bounds.X);

        var model = (DateChartViewModel)view.DataContext!;
        model.Show(Years(1997, [.. Enumerable.Repeat(1, 30)]));
        window.Width = 400;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var labels = view.FindControl<ItemsControl>("LabelList")!.FindDescendantOfType<ChartSlotsPanel>()!.Children;
        var shown = labels.Select((label, i) => (label, i)).Where(pair => pair.label.Opacity > 0).Select(pair => pair.i).ToList();
        Assert.InRange(shown.Count, 2, 15);
        Assert.Equal(29, shown[^1]);
        Assert.Single(shown.Zip(shown.Skip(1), (a, b) => b - a).Distinct());
        window.Close();
    });

    private static ItemsByDate Years(int first, int[] counts) =>
        new(false, [.. counts.Select((count, i) => new ItemsByDateBar(new DateTime(first + i, 1, 1), new DateTime(first + i + 1, 1, 1), count))]);

    private static List<Button> Bars(DateChartView view) =>
        [.. view.FindControl<ItemsControl>("BarList")!.GetVisualDescendants().OfType<Button>()];

    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private Window Show(ItemsByDate items, out DateChartView view)
    {
        var model = new DateChartViewModel(Localizer.Current, opened.Add);
        model.Show(items);
        view = new DateChartView { DataContext = model };
        var window = new Window { Width = 800, Height = 400, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }
}
