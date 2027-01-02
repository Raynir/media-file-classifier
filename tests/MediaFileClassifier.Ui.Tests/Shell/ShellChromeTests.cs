using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.Setup;
using MediaFileClassifier.Ui.Setup;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.Ui.Views;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// No side panels during setup (D1476), and toasts above a page's bottom buttons (D1475).
/// </summary>
public sealed class ShellChromeTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(fullStack: true);

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public Task Welcome_HasNoDetailsPanel_AndTheWizardNeitherPanelNorTheBanner() => RunAsync((window, shell) =>
    {
        shell.Regions.Browser = app.Services.GetRequiredService<WelcomeViewModel>();
        Settle();
        Assert.True(Named(window, "NavigationHost").IsEffectivelyVisible);
        Assert.False(Named(window, "DetailsHost").IsEffectivelyVisible);

        app.Services.GetRequiredService<SetupWizardHost>().Open(SetupWizardMode.Rerun);
        Settle();
        Assert.False(Named(window, "NavigationHost").IsEffectivelyVisible);
        Assert.False(Named(window, "DetailsHost").IsEffectivelyVisible);
        Assert.False(Named(window, "ModelBanner").IsEffectivelyVisible);
    });

    [Fact]
    public Task Toasts_StandAboveAPagesBottomButtons_AndComeBackDownWithoutThem() => RunAsync((window, shell) =>
    {
        var bar = new Border { Height = 80, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom };
        ToastFloor.SetIsButtonBar(bar, true);
        var view = window.GetVisualDescendants().OfType<MainView>().Single();
        var browser = (Border)Named(window, "BrowserArea");
        var page = browser.Child;
        var host = Named(window, "ToastHost");
        shell.Layout.Details.ToggleVisible();
        Settle();
        var usual = Bottom(host, view);

        browser.Child = bar;
        Settle();
        Assert.True(Bottom(host, view) <= bar.TranslatePoint(default, view)!.Value.Y);

        bar.IsVisible = false;
        Settle();
        Assert.Equal(usual, Bottom(host, view));

        browser.Child = page;
        Settle();
        Assert.Empty(view.ButtonBars);
    });

    private static double Bottom(Control host, Visual view) => host.TranslatePoint(new Point(0, host.Bounds.Height), view)!.Value.Y;

    private static Control Named(Window window, string name)
        => window.GetVisualDescendants().OfType<Control>().First(control => control.Name == name);

    private static void Settle()
    {
        for (var pass = 0; pass < 10; pass++)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }

    private Task RunAsync(Action<Window, MainWindowViewModel> test) => TestApp.RunAsync(() =>
    {
        var shell = app.Services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = shell, Width = 1280, Height = 800 };
        window.DataTemplates.Add(app.Services.GetRequiredService<ViewLocator>());
        window.Show();
        Settle();
        try
        {
            test(window, shell);
        }
        finally
        {
            window.Close();
        }
    });
}
