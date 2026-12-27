#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Views.Search;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Tests.Search.Filters;

/// <summary>
/// Tests for the keyboard in the Filters flyout (design E10-S05, section 5).
/// </summary>
public sealed class FilterKeyboardTests
{
    private static readonly IFilterDefinition Fact = new FilterGroupTests.Fact("fact", 710, FilterGroup.Content);
    private static readonly IFilterDefinition Switch = new FilterGroupTests.TickBox("switch");

    [Fact]
    public Task TheSwitch_IsOneTabStop_OnTheChosenPart() => TestApp.RunAsync(() =>
    {
        using var flyout = OpenFlyout();
        var parts = flyout.Parts();

        flyout.Heading(0).Focus(NavigationMethod.Tab);
        flyout.Press(PhysicalKey.Tab);
        Assert.Same(parts[0], flyout.Focused);

        flyout.Press(PhysicalKey.Tab);
        Assert.Same(flyout.Heading(1), flyout.Focused);

        flyout.Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(parts[0], flyout.Focused);
    });

    [Fact]
    public Task LeftAndRight_ChangeTheSwitch_AndTheTabStopFollows() => TestApp.RunAsync(() =>
    {
        using var flyout = OpenFlyout();
        var parts = flyout.Parts();
        parts[0].Focus(NavigationMethod.Tab);

        flyout.Press(PhysicalKey.ArrowRight);
        Assert.True(parts[1].IsChecked);
        Assert.Same(parts[1], flyout.Focused);

        flyout.Press(PhysicalKey.ArrowRight);
        flyout.Press(PhysicalKey.ArrowRight);
        Assert.True(parts[2].IsChecked);
        Assert.Same(parts[2], flyout.Focused);

        flyout.Press(PhysicalKey.ArrowLeft);
        Assert.True(parts[1].IsChecked);

        flyout.Heading(0).Focus(NavigationMethod.Tab);
        flyout.Press(PhysicalKey.Tab);
        Assert.Same(parts[1], flyout.Focused);
    });

    [Fact]
    public Task RightOpens_AndLeftCloses_AHeading() => TestApp.RunAsync(() =>
    {
        using var flyout = OpenFlyout();
        var heading = flyout.Heading(1);
        heading.Focus(NavigationMethod.Tab);
        Assert.False(heading.IsChecked);

        flyout.Press(PhysicalKey.ArrowRight);
        Assert.True(heading.IsChecked);
        Assert.Same(heading, flyout.Focused);

        flyout.Press(PhysicalKey.ArrowLeft);
        Assert.False(heading.IsChecked);
    });

    [Fact]
    public Task Escape_ClosesTheFlyout_AndReturnsTheFocusToTheFiltersButton() => TestApp.RunAsync(() =>
    {
        using var flyout = OpenFlyout();
        flyout.Parts()[0].Focus(NavigationMethod.Tab);

        flyout.Press(PhysicalKey.Escape);

        Assert.False(flyout.Button.Flyout!.IsOpen);
        Assert.Same(flyout.Button, flyout.Window.FocusManager!.GetFocusedElement());
    });

    private static OpenedFlyout OpenFlyout()
    {
        var sender = new FakeSender();
        var registry = new FilterRegistry([Fact, Switch]);
        var source = new SearchResultSource(new LibraryItemsSource(sender, new FakeBrowserSession(open: false), TimeProvider.System), sender, registry);
        var bar = new FilterBarViewModel(source, registry, TestLocalizer.EnUs());
        var view = new FilterBarView { DataContext = bar };
        var window = new Window { Width = 800, Height = 600, Content = view };
        window.Show();
        Run();

        var button = view.FindControl<Button>("FiltersButton")!;
        button.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Run();
        Assert.True(button.Flyout!.IsOpen);

        var panel = (FilterPanelView)((Flyout)button.Flyout).Content!;
        return new OpenedFlyout(window, button, panel);
    }

    private static void Run() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();

    private sealed record OpenedFlyout(Window Window, Button Button, FilterPanelView Panel) : IDisposable
    {
        public object? Focused => TopLevel.GetTopLevel(Panel)!.FocusManager!.GetFocusedElement();

        public ToggleButton Heading(int index) =>
            Panel.GetVisualDescendants().OfType<ToggleButton>().Where(header => header.Classes.Contains("FilterGroup")).ElementAt(index);

        public List<RadioButton> Parts() => Panel.GetVisualDescendants().OfType<RadioButton>().ToList();

        public void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            TopLevel.GetTopLevel(Panel)!.KeyPressQwerty(key, modifiers);
            Run();
        }

        public void Dispose() => Window.Close();
    }
}
