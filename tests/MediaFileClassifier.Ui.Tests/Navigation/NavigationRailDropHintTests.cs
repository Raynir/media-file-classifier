using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.Ui.Views.Navigation;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Navigation;

/// <summary>
/// The collapsed rail's drop hint (MFC-1102, D697): the rail has no room for text, so the hint opens beside the icon.
/// </summary>
public sealed class NavigationRailDropHintTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public Task Rail_OpensTheHintBesideTheEntryUnderTheDrag_AndClosesItWhenTheDragLeaves() => TestApp.RunAsync(async () =>
    {
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), Token);
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();
        app.Services.GetRequiredService<ShellLayout>().Navigation.IsCollapsed = true;
        var (window, view) = Show(panel);
        var entry = panel.Sections[0].Entries[0];

        Assert.All(Popups(view), popup => Assert.False(popup.IsOpen));

        entry.ActiveDropHint = "Add 3 to Wedding";
        Settle();
        var open = Assert.Single(Popups(view), popup => popup.IsOpen);
        Assert.Equal("Add 3 to Wedding", ((TextBlock)((Border)open.Child!).Child!).Text);
        Assert.Equal(PlacementMode.Right, open.Placement);

        entry.ActiveDropHint = null;
        Settle();
        Assert.All(Popups(view), popup => Assert.False(popup.IsOpen));
        window.Close();
    });

    [Fact]
    public Task Rail_ShowsNoHint_ForADropTheEntryRefuses() => TestApp.RunAsync(async () =>
    {
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), Token);
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();
        app.Services.GetRequiredService<ShellLayout>().Navigation.IsCollapsed = true;
        var (window, view) = Show(panel);
        var entry = panel.Sections[0].Entries[0];

        entry.IsDropRefused = true;
        entry.ActiveDropHint = "Not here";
        Settle();

        Assert.All(Popups(view), popup => Assert.False(popup.IsOpen));
        window.Close();
    });

    private static (Window Window, NavigationPanelView View) Show(NavigationPanelViewModel panel)
    {
        var view = new NavigationPanelView { DataContext = panel };
        var window = new Window { Width = 300, Height = 600, Content = view };
        window.Show();
        Settle();
        return (window, view);
    }

    private static List<Popup> Popups(NavigationPanelView view) => [.. view.GetVisualDescendants().OfType<Popup>()];

    private static void Settle()
    {
        for (var pass = 0; pass < 5; pass++)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }
}
