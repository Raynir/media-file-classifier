using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Controls;
using MediaFileClassifier.Ui.Dashboard;

namespace MediaFileClassifier.Ui.Tests.Dashboard;

/// <summary>
/// The dashboard's view: columns by width, keyboard and focus (design section 7).
/// </summary>
public sealed class DashboardViewTests
{
    private readonly List<string> opened = [];
    private readonly DashboardTestBed.Source<AttentionFigures> first = new() { Figures = new AttentionFigures("3 missing files") };
    private readonly DashboardTestBed.Source<AttentionFigures> second = new() { Figures = new AttentionFigures("2 items failed") };

    [Theory]
    [InlineData(1000, 4)]
    [InlineData(800, 2)]
    [InlineData(400, 1)]
    public Task Tiles_StandInColumnsByWidth(double width, int columns) => TestApp.RunAsync(() =>
    {
        using var bed = NewBed();
        bed.ShowView(width);

        Assert.Equal(columns, Named<ItemsControl>(bed, "TileList").FindDescendantOfType<UniformGrid>()!.Columns);
    });

    [Fact]
    public Task Opening_FocusesTheHeading_ThenTabGoesThroughTilesLinesAndRows() => TestApp.RunAsync(() =>
    {
        using var bed = NewBed();
        bed.ShowView();
        Assert.Equal("PageHeading", (Focused(bed) as Control)?.Name);

        var names = new List<string?>();
        for (var i = 0; i < 4; i++)
        {
            bed.Window!.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            names.Add(AutomationProperties.GetName((Control)Focused(bed)!));
        }

        Assert.Equal(
            ["Items: 5. 5 images. Opens all media.", "5 images", "Warning. 3 missing files. Opens the list.", "Warning. 2 items failed. Opens the list."],
            names);
    });

    [Fact]
    public Task TheKeyboard_OpensATileALineAndARow() => TestApp.RunAsync(() =>
    {
        using var bed = NewBed();
        bed.ShowView();

        for (var i = 0; i < 3; i++)
        {
            bed.Window!.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            bed.Window!.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        }

        Assert.Equal(["tile", "images", "first"], opened);
    });

    [Fact]
    public Task UpAndDown_MoveBetweenTheRows() => TestApp.RunAsync(() =>
    {
        using var bed = NewBed();
        bed.ShowView();
        FocusRow(bed, 0);

        bed.Window!.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Assert.Equal(1, FocusedRow(bed));
        bed.Window!.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Assert.Equal(1, FocusedRow(bed));
        bed.Window!.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        Assert.Equal(0, FocusedRow(bed));
    });

    [Fact]
    public Task ARowThatGoes_GivesItsFocusToTheNext_ThenToTheHeading() => TestApp.RunAsync(() =>
    {
        using var bed = NewBed();
        bed.ShowView();
        FocusRow(bed, 0);

        first.Figures = null;
        bed.Advance(1000);
        bed.ChangeItems();
        Assert.Equal("2 items failed", Assert.Single(bed.Model.AttentionRows).Text);
        Assert.Equal(0, FocusedRow(bed));

        second.Figures = null;
        bed.Advance(1000);
        bed.ChangeItems();
        Assert.Equal("PageHeading", (Focused(bed) as Control)?.Name);
        Assert.True(Named<Control>(bed, "NothingText").IsEffectivelyVisible);
    });

    [Fact]
    public Task AnEmptyLibrary_FocusesNothingOfTheHiddenFigures() => TestApp.RunAsync(() =>
    {
        using var bed = NewBed();
        bed.Sender.Folders = 0;
        bed.ShowView();

        Assert.True(Named<EmptyStateView>(bed, "EmptyState").IsEffectivelyVisible);
        Assert.False(Named<Control>(bed, "Scroller").IsEffectivelyVisible);
    });

    [Fact]
    public Task AMinimisedWindow_ReadsNothing() => TestApp.RunAsync(() =>
    {
        using var bed = NewBed();
        bed.ShowView();
        var reads = first.Reads;

        bed.Window!.WindowState = WindowState.Minimized;
        bed.Advance(5000);
        bed.ChangeItems();
        Assert.Equal(reads, first.Reads);

        bed.Window.WindowState = WindowState.Normal;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(reads + 1, first.Reads);
    });

    private static T Named<T>(DashboardTestBed bed, string name)
        where T : Control => bed.View.FindControl<T>(name) ?? throw new InvalidOperationException(name);

    private static IInputElement? Focused(DashboardTestBed bed)
    {
        Dispatcher.UIThread.RunJobs();
        return bed.Window!.FocusManager!.GetFocusedElement();
    }

    private static void FocusRow(DashboardTestBed bed, int index) => Assert.True(Rows(bed)[index].Focus());

    private static int FocusedRow(DashboardTestBed bed) => Rows(bed).IndexOf((Focused(bed) as Button)!);

    private static List<Button> Rows(DashboardTestBed bed) =>
        [.. Named<ItemsControl>(bed, "RowList").GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("Row"))];

    [Theory]
    [InlineData("a", -1, "Items: 5. 5 images. Opens all media.")]
    [InlineData("second", 1, "Warning. 2 items failed. Opens the list.")]
    [InlineData("gone", 0, "Warning. 3 missing files. Opens the list.")]
    [InlineData("gone", 5, "Warning. 2 items failed. Opens the list.")]
    public Task ComingBack_FocusesWhatWasClicked_OrTheNextRow(string id, int row, string focused) => TestApp.RunAsync(async () =>
    {
        using var bed = NewBed();
        bed.Show();
        bed.Model.ReturnTo = new DashboardOrigin(id, row);
        bed.ShowView();
        await TestWait.UntilAsync(
            () => Focused(bed) is Button button && AutomationProperties.GetName(button) == focused,
            () => $"focused: {Focused(bed)}");
        Assert.Null(bed.Model.ReturnTo);
    });

    [Fact]
    public Task AClick_IsRemembered_WithTheRowsPlace() => TestApp.RunAsync(() =>
    {
        using var bed = NewBed();
        bed.ShowView();
        FocusRow(bed, 1);

        bed.Window!.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        Assert.Equal(new DashboardOrigin("second", 1), bed.Model.LastClicked);
    });

    private DashboardTestBed NewBed() => new(dashboard =>
    {
        dashboard.Add(new DashboardTile("a", "Dashboard_Items", 1, _ => Task.FromResult<TileFigures?>(Tile()), () => opened.Add("tile"), "Dashboard_Opens_All"));
        dashboard.Add(Row("first", 1, first));
        dashboard.Add(Row("second", 2, second));
    });

    private TileFigures Tile() => new("5") { Lines = [new TileLine("5 images", () => opened.Add("images"), ChartColor.Images, 5)] };

    private AttentionRow Row(string id, int order, DashboardTestBed.Source<AttentionFigures> source) =>
        new(id, "Dashboard_Missing", order, AttentionSeverity.Warning, source.LoadAsync, () => opened.Add(id), "Dashboard_Opens_List");
}
