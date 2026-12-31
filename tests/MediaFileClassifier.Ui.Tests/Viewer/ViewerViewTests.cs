using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shortcuts;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Viewer;
using MediaFileClassifier.Ui.Views;
using MediaFileClassifier.Ui.Views.Details;
using MediaFileClassifier.Ui.Views.Viewer;
using MediaFileClassifier.Ui.Diagnostics;
using MediaFileClassifier.UseCases.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Viewer;

public sealed class ViewerViewTests
{
    [Fact]
    public Task Viewer_CoversTheShell_TakesTheKeyboard_AndOnlyItsShortcutsRun_UntilEscape() => TestApp.RunAsync(async () =>
    {
        await using var app = TestServices.Build(fullStack: true);
        var window = Show(app);
        var regions = app.Services.GetRequiredService<ShellRegions>();
        var layout = app.Services.GetRequiredService<ShellLayout>();
        var shell = window.GetVisualDescendants().OfType<DockPanel>().Single(panel => panel.Name == "Shell");

        regions.Viewer = app.Services.GetRequiredService<ViewerViewModel>();
        Dispatcher.UIThread.RunJobs();

        var view = Assert.Single(window.GetVisualDescendants().OfType<ViewerView>());
        Assert.False(shell.IsEffectivelyVisible);
        Assert.IsType<ZoomImage>(window.FocusManager?.GetFocusedElement());
        Assert.Equal("Full-screen viewer", Avalonia.Automation.AutomationProperties.GetName(view));
        var navigationShown = layout.Navigation.IsExpanded;
        window.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.Control);
        Assert.Equal(navigationShown, layout.Navigation.IsExpanded);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Null(regions.Viewer);
        Assert.True(shell.IsEffectivelyVisible);
        window.Close();
    });

    [Theory]
    [InlineData(WindowState.Normal)]
    [InlineData(WindowState.Maximized)]
    public Task ViewerFullScreen_CoversTheScreen_AndPutsTheWindowBackAsItWas(WindowState before) => TestApp.RunAsync(async () =>
    {
        await using var app = TestServices.Build(fullStack: true);
        var window = Show(app);
        var regions = app.Services.GetRequiredService<ShellRegions>();
        window.Width = 1000;
        window.Height = 700;
        window.WindowState = before;
        Dispatcher.UIThread.RunJobs();

        regions.IsViewerFullScreen = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(WindowState.FullScreen, window.WindowState);

        regions.IsViewerFullScreen = false;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(before, window.WindowState);
        if (before == WindowState.Normal)
        {
            Assert.Equal(new Size(1000, 700), new Size(window.Width, window.Height));
        }

        window.Close();
    });

    [Fact]
    public Task Escape_WithACardAboveTheViewer_ClosesTheCardFirst() => TestApp.RunAsync(async () =>
    {
        await using var app = TestServices.Build(fullStack: true);
        var window = Show(app);
        var regions = app.Services.GetRequiredService<ShellRegions>();
        var card = app.Services.GetRequiredService<CrashReportViewModel>();
        regions.Viewer = app.Services.GetRequiredService<ViewerViewModel>();
        Dispatcher.UIThread.RunJobs();

        card.Show(new CrashReport(DateTimeOffset.UnixEpoch, "1.0.0", new DiagnosticsReport("text", false), null));
        Dispatcher.UIThread.RunJobs();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.False(card.IsOpen);
        Assert.NotNull(regions.Viewer);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(regions.Viewer);
        window.Close();
    });

    private static MainWindow Show(TestServices app)
    {
        var window = new MainWindow(
            app.Services.GetRequiredService<LayoutStore>(),
            app.Services.GetRequiredService<ShortcutHandler>(),
            app.Services.GetRequiredService<QuitGuard>())
        {
            DataContext = app.Services.GetRequiredService<MainWindowViewModel>(),
        };
        window.DataTemplates.Add(app.Services.GetRequiredService<ViewLocator>());
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }
}
