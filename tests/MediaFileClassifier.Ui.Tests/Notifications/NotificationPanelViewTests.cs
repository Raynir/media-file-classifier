using MediaFileClassifier.Ui.Tests.Shortcuts;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Notifications;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Shortcuts;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.Views;
using MediaFileClassifier.Ui.Views.Notifications;
using MediaFileClassifier.UseCases;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Notifications;

/// <summary>
/// The bell and the notification panel in the main window: keyboard, focus, names, where it lies and when it closes
/// (E15-S02-T02, the design's section 7).
/// </summary>
public sealed class NotificationPanelViewTests
{
    [Fact]
    public Task TheShortcut_OpensAtTheFirstEntry_AndEscapeGivesTheFocusBack() => RunAsync(test =>
    {
        test.Notify("older");
        test.Notify("newer");
        var before = test.Focused;

        test.ToggleByShortcut();

        Assert.True(test.State.IsOpen);
        Assert.Equal("newer", test.FocusedMessage);

        test.Press(PhysicalKey.Escape);

        Assert.False(test.State.IsOpen);
        Assert.Same(before, test.Focused);

        test.ToggleByShortcut();
        test.ToggleByShortcut();
        Assert.False(test.State.IsOpen);
    });

    [Fact]
    public Task OpenedAtAnEntry_ItHasTheFocus_AlsoWhenThePanelIsOpen_AndLaterTheFirstOneAgain() => RunAsync(test =>
    {
        test.Notify("oldest");
        test.Notify("older");
        test.Notify("newer");
        var history = test.Services.GetRequiredService<INotificationHistory>();

        test.State.OpenAt(history.Entries.Single(entry => entry.Message == "older").Id);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("older", test.FocusedMessage);

        test.State.OpenAt(history.Entries.Single(entry => entry.Message == "oldest").Id);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("oldest", test.FocusedMessage);

        test.State.IsOpen = false;
        test.ToggleByShortcut();
        Assert.Equal("newer", test.FocusedMessage);
    });

    [Fact]
    public Task Delete_OnAnEntry_StaysThePanels_AgainstAGeneralShortcut() => RunAsync(test =>
    {
        var ran = KeyProbe.Attach(test.Window, KeyProbe.Chord(PhysicalKey.Delete), KeyProbe.Chord(PhysicalKey.X));
        test.Notify("a");
        test.Notify("b");
        test.ToggleByShortcut();
        var first = test.FocusedMessage;

        test.Press(PhysicalKey.Delete);
        test.Press(PhysicalKey.X);

        Assert.NotEqual(first, test.FocusedMessage);
        Assert.Equal([KeyProbe.Chord(PhysicalKey.X)], ran);
    });

    [Fact]
    public Task Arrows_HomeAndEnd_MoveBetweenEntries_AndDeleteMovesOn() => RunAsync(test =>
    {
        test.Notify("a");
        test.Notify("b");
        test.Notify("c");
        test.ToggleByShortcut();

        test.Press(PhysicalKey.ArrowDown);
        Assert.Equal("b", test.FocusedMessage);
        test.Press(PhysicalKey.End);
        Assert.Equal("a", test.FocusedMessage);
        test.Press(PhysicalKey.ArrowUp);
        Assert.Equal("b", test.FocusedMessage);
        test.Press(PhysicalKey.Home);
        Assert.Equal("c", test.FocusedMessage);

        test.Press(PhysicalKey.Delete);
        Assert.Equal("b", test.FocusedMessage);
        test.Press(PhysicalKey.End);
        test.Press(PhysicalKey.Delete);
        Assert.Equal("b", test.FocusedMessage);

        test.Press(PhysicalKey.Delete);
        Assert.Equal("UndoButton", (test.Focused as Control)?.Name);
    });

    [Fact]
    public Task Tab_GoesToTheEntrysButtonAndRemove_AndEnterRunsTheButton() => RunAsync(test =>
    {
        test.Notify("a");
        test.Notify("b", new NotificationAction("Show the status bar", "view.toggle-status-bar"));
        test.ToggleByShortcut();

        test.Press(PhysicalKey.Tab);
        Assert.Equal("Show the status bar", (test.Focused as ContentControl)?.Content);
        test.Press(PhysicalKey.Tab);
        Assert.Equal("RemoveButton", (test.Focused as Control)?.Name);

        test.Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        test.Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Equal("b", test.FocusedMessage);
        test.Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Equal("CloseButton", (test.Focused as Control)?.Name);
        test.Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Equal("ClearAllButton", (test.Focused as Control)?.Name);

        test.ToggleByShortcut();
        test.ToggleByShortcut();
        test.Press(PhysicalKey.Enter);

        Assert.False(test.State.IsOpen);
        Assert.False(test.Model.Layout.IsStatusBarVisible);
    });

    [Fact]
    public Task TheBell_TheListAndEachEntry_HaveNames() => RunAsync(test =>
    {
        test.Notify("Import failed", severity: NotificationSeverity.Error);
        var bell = test.Find<Button>("Bell");
        Assert.Equal("1 unread notification, 1 error", AutomationProperties.GetName(bell));
        Assert.Equal("1 unread notification, 1 error", ToolTip.GetTip(bell));

        test.ToggleByShortcut();

        Assert.Equal("Notifications", AutomationProperties.GetName(test.Find<ItemsControl>("Entries")));
        Assert.StartsWith("Unread. Error. Import failed. Today, ", AutomationProperties.GetName((Control)test.Focused!), StringComparison.Ordinal);
        Assert.Equal("Notifications", AutomationProperties.GetName(bell));
        Assert.Equal("Notifications (Ctrl+Shift+N)", ToolTip.GetTip(bell));
    });

    [Fact]
    public Task TheBell_IsTheLastSegment_AndTogglesThePanel() => RunAsync(test =>
    {
        var bell = test.Find<Button>("Bell");
        var statusBar = test.Window.GetVisualDescendants().OfType<StatusBarView>().Single();
        var right = bell.TranslatePoint(new Point(bell.Bounds.Width, 0), statusBar)!.Value.X;
        Assert.Equal(statusBar.Bounds.Width, right, 0.5);

        test.Click(bell);
        Assert.True(test.State.IsOpen);
        test.Click(bell);
        Assert.False(test.State.IsOpen);
    });

    [Fact]
    public Task AClickOutside_ClosesThePanel_AndOneInItOrOnAToastDoesNot() => RunAsync(test =>
    {
        test.Services.GetRequiredService<INotificationService>().Info("Search saved");
        test.ToggleByShortcut();

        test.Click(test.Find<Control>("EmptyState"));
        Assert.True(test.State.IsOpen);
        test.Click(test.Find<Control>("Toasts"));
        Assert.True(test.State.IsOpen);

        test.Click(test.Find<Control>("BrowserArea"));
        Assert.False(test.State.IsOpen);
    });

    [Fact]
    public async Task TheViewMenu_ClosesThePanelWithItsOwnItem_AndAnotherCommandClosesItToo()
    {
        // Opening a menu refreshes every command, which takes the full services.
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(() => ShowWindow(app.Services, CheckViewMenu));
    }

    [Fact]
    public Task TheToasts_StandLeftOfThePanel_AndAreNarrowerInASmallWindow() => RunAsync(test =>
    {
        test.Services.GetRequiredService<INotificationService>().Info("Search saved");
        Dispatcher.UIThread.RunJobs();
        var host = test.Find<ToastHostView>("ToastHost");
        Assert.Equal(360, host.Bounds.Width);

        test.ToggleByShortcut();

        var panel = test.Find<NotificationPanelView>("NotificationPanel");
        Assert.Equal(400, panel.Bounds.Width);
        Assert.Equal(360, host.Bounds.Width);
        AssertLeftOfPanel(test, host, panel);

        test.Window.Width = 720;
        Dispatcher.UIThread.RunJobs();

        Assert.InRange(host.Bounds.Width, 260, 300);
        AssertLeftOfPanel(test, host, panel);
        Assert.InRange(panel.Bounds.Height, 1, test.Window.Bounds.Height * 0.7);

        test.State.IsOpen = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(360, host.Bounds.Width);
    });

    [Fact]
    public Task WithTheStatusBarHidden_ThePanelOpensInTheSameCorner() => RunAsync(test =>
    {
        test.Model.Layout.IsStatusBarVisible = false;

        test.ToggleByShortcut();

        var panel = test.Find<NotificationPanelView>("NotificationPanel");
        var corner = panel.TranslatePoint(new Point(panel.Bounds.Width, panel.Bounds.Height), test.Window)!.Value;
        Assert.InRange(test.Window.Bounds.Width - corner.X, 0, 16);
        Assert.InRange(test.Window.Bounds.Height - corner.Y, 0, 16);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task HiddenOrMinimized_ThePanelCloses_AndWhatArrivesStaysUnread(bool hidden) => RunAsync(test =>
    {
        test.ToggleByShortcut();

        if (hidden)
        {
            test.Window.Hide();
        }
        else
        {
            test.Window.WindowState = WindowState.Minimized;
        }

        Dispatcher.UIThread.RunJobs();
        Assert.False(test.State.IsOpen);
        test.Notify("while away");

        if (hidden)
        {
            test.Window.Show();
        }
        else
        {
            test.Window.WindowState = WindowState.Normal;
        }

        Dispatcher.UIThread.RunJobs();
        Assert.Equal("1", test.Find<TextBlock>("Count").Text);
        test.ToggleByShortcut();
        Assert.Equal("while away", test.FocusedMessage);
    });

    private static void CheckViewMenu(Running test)
    {
        var view = test.Window.GetVisualDescendants().OfType<MenuItem>()
            .First(item => (item.DataContext as MenuGroupViewModel)?.Group == CommandGroups.View);

        foreach (var id in new[] { NotificationCommands.Toggle, "view.toggle-status-bar" })
        {
            test.ToggleByShortcut();
            test.Click(view);
            Assert.True(test.State.IsOpen);

            view.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            var item = view.GetLogicalDescendants().OfType<MenuItem>().First(entry => (entry.DataContext as AppCommand)?.Id == id);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            view.IsSubMenuOpen = false;

            // Its own item closes it by its command, which the press on "View" mustn't have done first.
            Assert.False(test.State.IsOpen);
        }
    }

    private static void AssertLeftOfPanel(Running test, Control host, Control panel)
    {
        var toastsRight = host.TranslatePoint(new Point(host.Bounds.Width, 0), test.Window)!.Value.X;
        var panelLeft = panel.TranslatePoint(default, test.Window)!.Value.X;
        Assert.True(toastsRight <= panelLeft, $"The toasts end at {toastsRight}, the panel starts at {panelLeft}.");
    }

    private static Task RunAsync(Action<Running> test) => TestApp.RunAsync(() =>
    {
        using var services = new ServiceCollection()
            .AddSingleton<IAppPaths>(new FakeAppPaths())
            .AddSingleton<INotificationHistoryStore>(new InMemoryNotificationHistoryStore())
            .AddSingleton<IFolderLauncher>(new FakeFolderLauncher())
            .AddSingleton<ICapabilityGate>(new FakeCapabilityGate())
            .AddSingleton<ISettingsStore>(new InMemorySettingsStore())
            .AddSingleton<IPlatformServices>(new FakePlatformServices())
            .AddSingleton<Infrastructure.Abstractions.Jobs.IJobProgress>(new FakeJobProgress())
            .AddSingleton<Infrastructure.Abstractions.Libraries.ILibrarySession>(new FakeBrowserSession(open: false))
            .AddUseCases()
            .AddSingleton<ISettingsService>(new Shell.FakeSettingsService())
            .AddUi()
            .BuildServiceProvider();
        ShowWindow(services, test);
    });

    private static void ShowWindow(IServiceProvider services, Action<Running> test)
    {
        var model = services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = model, Width = 1280, Height = 800 };
        window.DataTemplates.Add(services.GetRequiredService<ViewLocator>());
        services.GetRequiredService<ShortcutHandler>().Attach(window);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            test(new Running(services, window, model));
        }
        finally
        {
            window.Close();
        }
    }

    private sealed record Running(IServiceProvider Services, MainWindow Window, MainWindowViewModel Model)
    {
        public Ui.Notifications.NotificationPanelState State => Model.NotificationPanel!.State;

        public IInputElement? Focused => Window.FocusManager!.GetFocusedElement();

        public string? FocusedMessage => ((Focused as Control)?.DataContext as Ui.Notifications.NotificationRowViewModel)?.Message;

        public void Notify(string message, NotificationAction? action = null, NotificationSeverity severity = NotificationSeverity.Success)
        {
            Services.GetRequiredService<INotificationService>().Notify(new Notification(message, severity, action) { Kept = true });
            Dispatcher.UIThread.RunJobs();
        }

        public void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPressQwerty(key, modifiers);
            Window.KeyReleaseQwerty(key, modifiers);
            Dispatcher.UIThread.RunJobs();
        }

        public void ToggleByShortcut() => Press(PhysicalKey.N, RawInputModifiers.Control | RawInputModifiers.Shift);

        public void Click(Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window)!.Value;
            Window.MouseDown(point, MouseButton.Left);
            Window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        public T Find<T>(string name)
            where T : Control =>
            Window.GetVisualDescendants().OfType<T>().First(control => control.Name == name);
    }
}
