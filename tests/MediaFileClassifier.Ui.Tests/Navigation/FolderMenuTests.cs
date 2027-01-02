#pragma warning disable RS0030 // wall-clock reads in test data, MFC-1137
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.Ui.Views.Navigation;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Navigation;

/// <summary>
/// The context menu of a folder in the navigation panel (MFC-1259).
/// </summary>
public sealed class FolderMenuTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(configure: services => services.AddSingleton<Infrastructure.Abstractions.Jobs.IJobProgress>(new FakeJobProgress()));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnIndexedFolder_HasItsActions_AndManageFoldersInAGroupOfItsOwn()
    {
        app.Platform.CanRevealInFileExplorer = true;

        var entry = await FolderEntryAsync();

        Assert.Equal(
            ["Rescan", "Analyze", "Reveal in File Explorer", "Export this folder…", "Manage folders…"],
            entry.Actions.Select(action => action.Label));
        Assert.Equal("Manage folders…", Assert.Single(entry.Actions, action => action.StartsGroup).Label);
    }

    [Fact]
    public async Task ASubfolder_OnlyRevealsItself()
    {
        app.Platform.CanRevealInFileExplorer = true;
        var entry = await FolderEntryAsync();
        entry.IsExpanded = true;
        await entry.LoadChildrenAsync();

        var action = Assert.Single(Assert.Single(entry.Children).Actions);
        action.Command.Execute(null);

        Assert.Equal("Reveal in File Explorer", action.Label);
        Assert.Equal("2024", Assert.Single(app.Platform.Revealed).RelativePath);
    }

    [Fact]
    public async Task Reveal_AfterTheFolderMoved_OpensItsNewPlace()
    {
        app.Platform.CanRevealInFileExplorer = true;
        var entry = await FolderEntryAsync();
        var library = app.Services.GetRequiredService<ILibrarySession>().Current!;
        var folder = Assert.Single(await library.Folders.GetAllAsync(Token));
        var moved = Path.Combine(app.Root, "moved");
        folder.Relink(moved, moved, DateTimeOffset.UtcNow);
        await library.Folders.UpdateAsync(folder, Token);

        await app.Services.GetRequiredService<NavigationPanelViewModel>().RefreshAsync();
        entry.Actions.Single(action => action.Label == "Reveal in File Explorer").Command.Execute(null);

        Assert.Equal(moved, Assert.Single(app.Platform.Revealed).Folder.Id);
    }

    [Fact]
    public async Task WithoutFileExplorer_RevealIsLeftOut()
    {
        var entry = await FolderEntryAsync();
        entry.IsExpanded = true;
        await entry.LoadChildrenAsync();

        Assert.DoesNotContain(entry.Actions, action => action.Label == "Reveal in File Explorer");
        Assert.Empty(Assert.Single(entry.Children).Actions);
    }

    [Fact]
    public async Task RightClickingAFolder_OpensItsMenu_WithASeparatorBeforeManageFolders()
    {
        await TestApp.RunAsync(async () =>
        {
            await FolderEntryAsync();
            var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
            var window = new Window { Width = 320, Height = 900, Content = new NavigationPanelView { DataContext = panel } };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var row = window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "photos");
            ContextMenu? menu = null;
            using var opened = MenuBase.OpenedEvent.AddClassHandler<ContextMenu>((sender, _) => menu = sender, handledEventsToo: true);

            row.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = InputElement.ContextRequestedEvent });
            Dispatcher.UIThread.RunJobs();

            Assert.NotNull(menu);
            var items = menu.Items.OfType<Control>().ToList();
            Assert.Equal(typeof(Separator), items[^2].GetType());
            Assert.Equal("Manage folders…", ((MenuItem)items[^1]).Header);
            menu.Close();
            window.Close();
        });
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private async Task<NavigationEntry> FolderEntryAsync()
    {
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), Token);
        var library = app.Services.GetRequiredService<ILibrarySession>().Current!;
        var folder = IndexedFolder.Create(library.Library.Id, Path.Combine(app.Root, "photos"), Path.Combine(app.Root, "photos"), DateTimeOffset.UtcNow);
        await library.Folders.AddAsync(folder, Token);
        var now = DateTimeOffset.UtcNow;
        var item = MediaItem.Discover(folder.Id, RelativePath.From("2024/a.jpg"), MediaType.Image, 1, now, now, null, now);
        item.ChangeStatus(MediaItemStatus.Pending, now);
        await library.Items.AddRangeAsync([item], Token);
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();
        return panel.Sections.Single(section => section.Key == FolderNavigation.SectionKey).Entries.Single();
    }
}
