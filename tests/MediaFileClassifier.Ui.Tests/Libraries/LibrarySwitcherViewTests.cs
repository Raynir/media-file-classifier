using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.Ui.Views.Libraries;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Libraries;

public sealed class LibrarySwitcherViewTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task List_FocusesTheRowAfterTheOpenOne_ArrowsOnlyMove_AndEscReturnsToTheButton() => TestApp.RunAsync(async () =>
    {
        await using var app = TestServices.Build(fullStack: true);
        var sender = app.Services.GetRequiredService<ISender>();
        await sender.Send(new CreateLibraryCommand("Family", app.Root), Token);
        await sender.Send(new CreateLibraryCommand("Archive", app.Root), Token);
        Dispatcher.UIThread.RunJobs();
        using var switcher = app.Services.GetRequiredService<LibrarySwitcherViewModel>();
        var view = new LibrarySwitcherView { DataContext = switcher };
        var window = new Window { Width = 800, Height = 600, Content = view };
        window.Show();
        var button = view.FindControl<Button>("SwitcherButton")!;
        button.Focus(NavigationMethod.Tab);

        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        await switcher.Loading;
        await TestWait.UntilAsync(() => Focused(view)?.DataContext is LibrarySwitcherRowViewModel, () => "no row took the focus");

        var row = (LibrarySwitcherRowViewModel)Focused(view)!.DataContext!;
        Assert.Equal("Family", row.Name);
        var top = TopLevel.GetTopLevel(Focused(view))!;
        top.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(switcher.IsListOpen);
        Assert.Equal("Archive", ((LibrarySwitcherRowViewModel)Focused(view)!.DataContext!).Name);

        top.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Assert.IsType<Button>(Focused(view));
        top.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        Assert.IsType<ListBoxItem>(Focused(view));

        top.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.False(switcher.IsListOpen);
        Assert.Same(button, window.FocusManager!.GetFocusedElement());

        // And again: the second time the rows are there before the popup is.
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        await switcher.Loading;
        await TestWait.UntilAsync(() => Focused(view)?.DataContext is LibrarySwitcherRowViewModel, () => "no row took the focus again");
        window.Close();
    });

    [Fact]
    public Task RowMenu_ClosedWithEsc_GivesTheFocusBackToItsRow_SoTheNextEscClosesTheList() => TestApp.RunAsync(async () =>
    {
        await using var app = TestServices.Build(fullStack: true);
        var sender = app.Services.GetRequiredService<ISender>();
        await sender.Send(new CreateLibraryCommand("Family", app.Root), Token);
        await sender.Send(new CreateLibraryCommand("Archive", app.Root), Token);
        Dispatcher.UIThread.RunJobs();
        using var switcher = app.Services.GetRequiredService<LibrarySwitcherViewModel>();
        var view = new LibrarySwitcherView { DataContext = switcher };
        var window = new Window { Width = 800, Height = 600, Content = view };
        window.Show();
        view.FindControl<Button>("SwitcherButton")!.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        await switcher.Loading;
        await TestWait.UntilAsync(() => Focused(view) is ListBoxItem, () => "no row took the focus");
        var row = (ListBoxItem)Focused(view)!;
        var more = row.GetVisualDescendants().OfType<Button>().First(button => button.Classes.Contains("RowMenu"));
        var menu = (MenuFlyout)more.Flyout!;
        var opened = false;
        menu.Opened += (_, _) => opened = true;

        TopLevel.GetTopLevel(row)!.KeyPressQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
        await TestWait.UntilAsync(() => Dispatched(() => opened && menu.IsOpen), () => "the row menu didn't open");
        var inMenu = (Control)Focused(view)!;
        inMenu.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = inMenu });
        await TestWait.UntilAsync(() => Dispatched(() => !menu.IsOpen), () => "the row menu didn't close");

        Assert.True(switcher.IsListOpen);
        await TestWait.UntilAsync(() => ReferenceEquals(Focused(view), row), () => $"the focus is on {Focused(view)?.GetType().Name ?? "nothing"}");
        TopLevel.GetTopLevel(row)!.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(switcher.IsListOpen);
        window.Close();
    });

    [Fact]
    public Task ControlsWithoutTheirOwnText_HaveAccessibleNames() => TestApp.RunAsync(async () =>
    {
        await using var app = TestServices.Build(fullStack: true);
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), Token);
        Dispatcher.UIThread.RunJobs();
        using var switcher = app.Services.GetRequiredService<LibrarySwitcherViewModel>();
        var view = new LibrarySwitcherView { DataContext = switcher };
        var window = new Window { Width = 800, Height = 600, Content = view };
        window.Show();
        view.FindControl<Button>("SwitcherButton")!.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        await switcher.Loading;
        await TestWait.UntilAsync(() => Focused(view) is ListBoxItem, () => "no row took the focus");
        var row = (ListBoxItem)Focused(view)!;

        Assert.Contains("Family", AutomationProperties.GetName(view.FindControl<Button>("SwitcherButton")!), StringComparison.Ordinal);
        Assert.Contains("Family", AutomationProperties.GetName(view.FindControl<Button>("RailButton")!), StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(view.FindControl<ListBox>("Libraries")!)));
        Assert.Contains("Family", AutomationProperties.GetName(row), StringComparison.Ordinal);
        var more = row.GetVisualDescendants().OfType<Button>().First(button => button.Classes.Contains("RowMenu"));
        Assert.Contains("Family", AutomationProperties.GetName(more), StringComparison.Ordinal);
        var delete = ((MenuFlyout)more.Flyout!).Items.OfType<MenuItem>().Single(item => item.Classes.Contains("Destructive"));
        Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(delete)));
        window.Close();
    });

    private static bool Dispatched(Func<bool> condition)
    {
        Dispatcher.UIThread.RunJobs();
        return condition();
    }

    // The focused control of the list, which is in a popup.
    private static Control? Focused(LibrarySwitcherView view)
    {
        Dispatcher.UIThread.RunJobs();
        var list = view.FindControl<Popup>("ListPopup")!.Child!;
        return TopLevel.GetTopLevel(list)?.FocusManager?.GetFocusedElement() as Control;
    }
}
