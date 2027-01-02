using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.Views;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Path = System.IO.Path;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// The buttons that reopen a collapsed panel sit in a page's first row and take no row of their own (D1470).
/// </summary>
public sealed class PanelOpenButtonTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(fullStack: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Theory]
    [InlineData(1280)]
    [InlineData(720)]
    public Task Grid_ShowsTheButtons_OnlyWhileAPanelIsNotOnScreen_AndNoRowForThem(double width) => TestApp.RunAsync(async () =>
    {
        var folder = Path.Combine(app.Root, "library");
        Directory.CreateDirectory(folder);
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", folder), Token);
        var shell = app.Services.GetRequiredService<MainWindowViewModel>();
        var grid = app.Services.GetRequiredService<ViewModels.Browser.ThumbnailGridViewModel>();
        shell.Regions.Browser = grid;
        var window = new MainWindow { DataContext = shell, Width = width, Height = 600 };
        window.DataTemplates.Add(app.Services.GetRequiredService<ViewLocator>());
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var narrow = width < 800;

        var navigation = Named(window, "OpenNavigationButton");
        var details = Named(window, "OpenDetailsButton");
        Assert.Equal(narrow, navigation is { IsEffectivelyVisible: true });
        Assert.Equal(narrow, details is { IsEffectivelyVisible: true });

        var row = window.GetVisualDescendants().OfType<PageHeaderRow>().Single(candidate => candidate.IsEffectivelyVisible);
        var browser = window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "BrowserArea");
        Assert.Equal(0, row.TranslatePoint(default, browser)!.Value.Y);
        window.Close();
    });

    private static Button? Named(Window window, string name)
        => window.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == name && button.IsEffectivelyVisible);
}
