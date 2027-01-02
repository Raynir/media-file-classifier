using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.Ui.Views;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Path = System.IO.Path;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// The navigation panel's header row and rows (MFC-1265): one row for the menu button and the library switcher,
/// counts under the section buttons, hint rows that can't be picked, and one selection look (D1468, D1469).
/// </summary>
public sealed class NavigationHeaderTests : IAsyncDisposable
{
    private const string LibraryName = "Family photos and videos from every holiday since the summer of 2009";

    private readonly TestServices app = TestServices.Build(fullStack: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public Task Expanded_MenuButtonAndSwitcherShareARow_ThatEndsAtTheToolbarsLine() => RunAsync((window, shell, panel) =>
    {
        var menu = Named<Button>(window, "NavigationMenuButton");
        var switcher = Named<Button>(window, "SwitcherButton");
        var header = Named<DockPanel>(window, "NavigationHeader");
        var headerLine = (Border)header.GetVisualParent()!;

        Assert.Equal(Bounds(menu, window).Center.Y, Bounds(switcher, window).Center.Y, tolerance: 1);
        Assert.True(Bounds(menu, window).Right < Bounds(switcher, window).Left);
        Assert.Equal(
            Resource<double>(window, "Size.Toolbar"),
            Bounds(headerLine, window).Bottom - Bounds(Named<Border>(window, "NavigationPanel"), window).Top,
            precision: 0);
        Assert.Equal(Resource<double>(window, "Size.Icon.Medium"), menu.GetVisualDescendants().OfType<PathIcon>().Single().Bounds.Width);
    });

    [Fact]
    public Task Rail_StacksTheTwoIcons_AtOneSize() => RunAsync((window, shell, panel) =>
    {
        shell.Layout.Navigation.IsCollapsed = true;
        Settle();

        var menu = Named<Button>(window, "NavigationMenuButton");
        var switcher = Named<Button>(window, "RailButton");

        Assert.Equal(Bounds(menu, window).Center.X, Bounds(switcher, window).Center.X, precision: 0);
        Assert.True(Bounds(menu, window).Bottom <= Bounds(switcher, window).Top);
        var size = Resource<double>(window, "Size.Icon");
        Assert.All(
            new[] { menu, switcher },
            button => Assert.Equal(size, button.GetVisualDescendants().OfType<PathIcon>().Single().Bounds.Width));
    });

    [Fact]
    public Task Rail_LeavesOutHintRows_AndSectionsWithNothingElse() => RunAsync((window, shell, panel) =>
    {
        shell.Layout.Navigation.IsCollapsed = true;
        Settle();

        var hinted = panel.Sections.Where(section => section.Entries.Any(entry => entry.IsMuted)).ToList();
        Assert.NotEmpty(hinted);
        Assert.All(hinted, section => Assert.False(section.HasRailEntries));
        var rail = Named<ScrollViewer>(window, "RailScroller");
        var shown = rail.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToList();
        Assert.DoesNotContain(shown, button => button.CommandParameter is NavigationEntry { IsMuted: true });
        Assert.DoesNotContain(
            rail.GetVisualDescendants().OfType<Border>(),
            border => border.IsEffectivelyVisible && border.DataContext is NavigationSection { HasRailEntries: false });
    });

    [Fact]
    public Task Count_EndsWhereTheSectionButtonsIconEnds() => RunAsync((window, shell, panel) =>
    {
        var entry = panel.Sections[0].Entries.Single(candidate => candidate.Key == "all");
        entry.Count = 12;
        Settle();
        var tree = Named<TreeView>(window, "Tree");

        var count = tree.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "12" && text.IsEffectivelyVisible);
        var action = tree.GetVisualDescendants().OfType<Button>()
            .First(button => button.IsEffectivelyVisible && button.Classes.Contains("Icon") && button.DataContext is NavigationSection);
        var icon = action.GetVisualDescendants().OfType<PathIcon>().Single();

        Assert.Equal(Bounds(icon, window).Right, Bounds(count, window).Right, precision: 0);
    });

    [Fact]
    public Task HintRow_CannotBeClickedOrReachedWithTheArrows() => RunAsync((window, shell, panel) =>
    {
        var section = panel.Sections.First(candidate => candidate.Entries is [{ IsMuted: true }]);
        var hint = section.Entries[0];
        var tree = Named<TreeView>(window, "Tree");
        var row = tree.GetVisualDescendants().OfType<TreeViewItem>().Single(item => ReferenceEquals(item.DataContext, hint));
        var selected = panel.SelectedItem;

        var point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Settle();
        Assert.Same(selected, panel.SelectedItem);
        Assert.NotSame(hint, tree.SelectedItem);

        var header = tree.GetVisualDescendants().OfType<TreeViewItem>().Single(item => ReferenceEquals(item.DataContext, section));
        Assert.True(header.Focus(NavigationMethod.Tab));
        tree.SelectedItem = section;
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Settle();

        // The row after the hint, and back again.
        var after = Assert.IsType<NavigationSection>(tree.SelectedItem);
        Assert.NotSame(section, after);
        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        Settle();
        Assert.Same(section, tree.SelectedItem);
    });

    [Fact]
    public Task SelectedRow_HasTheAppsSelectionLook_InBothThemes() => RunAsync((window, shell, panel) =>
    {
        var tree = Named<TreeView>(window, "Tree");
        var row = tree.GetVisualDescendants().OfType<TreeViewItem>().First(item => item.IsSelected);
        var fill = row.GetVisualDescendants().OfType<Border>().First(border => border.Name == "PART_LayoutRoot");

        foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            window.RequestedThemeVariant = variant;
            Settle();

            Assert.Equal(Color("Brush.State.Selected", variant), ((ISolidColorBrush)fill.Background!).Color);
            Assert.Equal(Color("Brush.Border.Selected", variant), ((ISolidColorBrush)fill.BorderBrush!).Color);
        }
    });

    [Fact]
    public Task Switcher_TooltipGivesTheWholeNameAndWraps() => RunAsync((window, shell, panel) =>
    {
        var switcher = Named<Button>(window, "SwitcherButton");
        ToolTip.SetIsOpen(switcher, true);
        Settle();
        var tip = Assert.IsType<TextBlock>(ToolTip.GetTip(switcher));

        Assert.StartsWith(LibraryName, tip.Text);
        Assert.Equal(TextWrapping.Wrap, tip.TextWrapping);
    });

    private static T Resource<T>(Window window, string key) => Assert.IsType<T>(window.TryFindResource(key, out var value) ? value : null);

    private static Color Color(string key, ThemeVariant variant)
    {
        Assert.True(Application.Current!.TryGetResource(key, variant, out var value));
        return ((ISolidColorBrush)value!).Color;
    }

    private static Rect Bounds(Visual visual, Window window) => new(visual.TranslatePoint(default, window)!.Value, visual.Bounds.Size);

    private static T Named<T>(Window window, string name)
        where T : Control
        => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static void Settle()
    {
        for (var pass = 0; pass < 5; pass++)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }

    private Task RunAsync(Action<Window, MainWindowViewModel, NavigationPanelViewModel> test) => TestApp.RunAsync(async () =>
    {
        var folder = Path.Combine(app.Root, "library");
        Directory.CreateDirectory(folder);
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand(LibraryName, folder), Token);
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        var shell = app.Services.GetRequiredService<MainWindowViewModel>();
        shell.Regions.Navigation = panel;
        await panel.ActivateAsync();
        var window = new MainWindow { DataContext = shell, Width = 1280, Height = 800 };
        window.DataTemplates.Add(app.Services.GetRequiredService<ViewLocator>());
        window.Show();
        Settle();
        try
        {
            test(window, shell, panel);
        }
        finally
        {
            window.Close();
        }
    });
}
