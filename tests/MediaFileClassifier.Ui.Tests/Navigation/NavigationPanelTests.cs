#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Duplicates;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.Libraries.RemoveFolder;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Navigation;

/// <summary>
/// End-to-end tests of the navigation panel (E13-S02) with real library storage in a temporary folder.
/// </summary>
public sealed class NavigationPanelTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(configure: services => services.AddSingleton<Infrastructure.Abstractions.Jobs.IJobProgress>(new FakeJobProgress()));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IOpenLibrary Library => app.Services.GetRequiredService<ILibrarySession>().Current!;

    private LibraryItemsSource Source => app.Services.GetRequiredService<LibraryItemsSource>();

    [Fact]
    public async Task Panel_ShowsTheSectionsWithCounts_AndEachEntryScopesTheBrowser()
    {
        var (photos, _) = await CreateLibraryAsync();
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();

        await panel.ActivateAsync();

        Assert.Equal(["Library", "Collections", "Saved searches", "Folders"], panel.Sections.Select(section => section.Title));
        var library = panel.Sections[0];
        Assert.Equal(["Dashboard", "All media", "Recently imported", "Favorites", "Pending review", "New suggestions", "Duplicates", "Tags"], library.Entries.Select(entry => entry.Label));
        Assert.Equal([(int?)null, 6, 5, 0, 0, 0, 0, null], library.Entries.Select(entry => entry.Count));
        Assert.Null(library.Entries[4].CountText);
        Assert.Null(library.Entries[5].CountText);
        Assert.Null(library.Entries[6].CountText);
        Assert.Same(library.Entries[1], panel.SelectedEntry);
        Assert.Equal(6, await Source.CountAsync(Token));

        var folders = panel.Sections[3];
        Assert.Equal(["photos:4", "videos:2"], folders.Entries.Select(entry => $"{entry.Label}:{entry.Count}").Order(StringComparer.Ordinal));

        // Recently imported: the last 7 days (D053).
        panel.Select(library.Entries[2]);
        Assert.Equal(5, await Source.CountAsync(Token));

        // A folder, then one of its subfolders, scope the browser to their items.
        var photosEntry = Entry(panel, "photos");
        panel.Select(photosEntry);
        Assert.Equal(new FolderScope(photos.Id), Source.Scope);
        Assert.Equal(4, await Source.CountAsync(Token));

        photosEntry.IsExpanded = true;
        await photosEntry.LoadChildrenAsync();
        Assert.Equal(["2024:3"], photosEntry.Children.Select(child => $"{child.Label}:{child.Count}"));
        var year = photosEntry.Children[0];
        await year.LoadChildrenAsync();
        Assert.Equal(["trip:2"], year.Children.Select(child => $"{child.Label}:{child.Count}"));
        panel.Select(year.Children[0]);
        Assert.Equal(2, await Source.CountAsync(Token));
        Assert.True(year.Children[0].IsSelected);
        Assert.False(photosEntry.IsSelected);
    }

    [Fact]
    public async Task ShowRecentlyImportedCommand_SelectsTheRecentlyImportedEntry_AndIsDisabledWithoutALibrary()
    {
        var registry = app.Services.GetRequiredService<CommandRegistry>();
        var command = registry[NavigationCommands.ShowRecentlyImported];
        Assert.False(command.IsEnabled);

        await CreateLibraryAsync();
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();
        command.Refresh();
        Assert.True(command.IsEnabled);
        Assert.Equal(BrowseScope.All, Source.Scope);

        await command.ExecuteAsync();

        Assert.Equal(BrowseScope.RecentlyImported, Source.Scope);
        Assert.Equal(LibraryNavigation.RecentlyImportedKey, panel.SelectedEntry?.Key);
        Assert.True(panel.Sections[0].Entries[2].IsSelected);
        Assert.Equal(5, await Source.CountAsync(Token));
    }

    [Fact]
    public async Task EveryNotificationAction_NamesARegisteredCommand_ThatIsEnabledWithALibrary()
    {
        await using var withJobs = TestServices.Build(fullStack: true);
        await withJobs.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", withJobs.Root), Token);
        var registry = withJobs.Services.GetRequiredService<CommandRegistry>();
        registry.Refresh();

        // Show imported items (import), View failed items (jobs that had failures), Open settings (e.g. a provider error),
        // Open New suggestions (staged results).
        Assert.Equal("library.show-recently-imported", JobNotifications.ImportedItemsCommand);
        foreach (var id in new[] { JobNotifications.ImportedItemsCommand, ProcessingCommands.OpenQueue, SettingsCommands.OpenSettings, NavigationCommands.ShowNewSuggestions })
        {
            Assert.True(registry.TryGet(id, out var command), id);
            Assert.True(command.IsEnabled, id);
        }
    }

    [Fact]
    public async Task Favorites_CountsLive_AndOpensTheFavoritesOnly()
    {
        await CreateLibraryAsync();
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();
        var favorites = panel.Sections[0].Entries[3];

        // Two items the Favorites entry shows: ids are random, so the first two by id can include the excluded one.
        var ids = (await Library.Items.GetPageAsync(0, 10, Token))
            .Where(item => item.Status != MediaItemStatus.Excluded)
            .Take(2)
            .Select(item => item.Id)
            .ToList();
        await app.Services.GetRequiredService<ISender>().Send(new UseCases.Favorites.ToggleFavorite.ToggleFavoriteCommand(ids), Token);
        await panel.RefreshAsync();
        panel.Select(favorites);

        Assert.Equal(2, favorites.Count);
        Assert.Equal(BrowseScope.Favorites, Source.Scope);
        Assert.Equal(2, await Source.CountAsync(Token));

        await app.Services.GetRequiredService<ISender>().Send(new UseCases.Favorites.ToggleFavorite.ToggleFavoriteCommand(ids), Token);
        await panel.RefreshAsync();

        Assert.Equal(0, favorites.Count);
    }

    [Fact]
    public async Task Refresh_UpdatesCountsAndExpandedSubfolders_AndARemovedFolderFallsBackToAllMedia()
    {
        var (photos, videos) = await CreateLibraryAsync();
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();
        var photosEntry = Entry(panel, "photos");
        photosEntry.IsExpanded = true;
        await photosEntry.LoadChildrenAsync();
        panel.Select(Entry(panel, "videos"));

        await Library.Items.AddRangeAsync([Item(photos, "2025/new.jpg"), Item(photos, "2024/more.jpg")], Token);
        await app.Services.GetRequiredService<ISender>().Send(new RemoveFolderCommand(videos.Id), Token);
        await panel.RefreshAsync();

        Assert.Equal([(int?)null, 6, 5, 0, 0, 0, 0, null], panel.Sections[0].Entries.Select(entry => entry.Count));
        var entry = Assert.Single(panel.Sections[3].Entries);
        Assert.Same(photosEntry, entry);
        Assert.Equal(6, entry.Count);
        Assert.Equal(["2024:4", "2025:1"], entry.Children.Select(child => $"{child.Label}:{child.Count}"));
        Assert.Same(panel.Sections[0].Entries[1], panel.SelectedEntry);
        Assert.Equal(BrowseScope.All, Source.Scope);
    }

    [Fact]
    public async Task OfflineFolder_IsMarked_AndStillBrowsable()
    {
        var (photos, _) = await CreateLibraryAsync();
        photos.MarkOffline(DateTimeOffset.UtcNow);
        await Library.Folders.UpdateAsync(photos, Token);
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();

        await panel.ActivateAsync();

        var entry = Entry(panel, "photos");
        Assert.True(entry.IsOffline);
        Assert.False(Entry(panel, "videos").IsOffline);
        Assert.Contains("Offline", entry.ToolTip, StringComparison.Ordinal);
        panel.Select(entry);
        Assert.Equal(4, await Source.CountAsync(Token));
    }

    [Fact]
    public async Task CollapsingASection_IsRememberedInTheLayout()
    {
        await CreateLibraryAsync();
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        var layout = app.Services.GetRequiredService<ShellLayout>();

        panel.Sections[3].IsExpanded = false;

        Assert.Equal(["folders"], layout.CollapsedNavigationSections);
        layout.Reset();
        Assert.True(panel.Sections[3].IsExpanded);
    }

    [Fact]
    public async Task AnotherEpic_AddsASectionWithoutChangingThePanel()
    {
        await CreateLibraryAsync();
        var panel = new NavigationPanelViewModel(
            [.. app.Services.GetServices<INavigationContributor>(), new TestContributor()],
            Source,
            app.Services.GetRequiredService<ILibrarySession>(),
            app.Services.GetRequiredService<ShellLayout>(),
            app.Services.GetRequiredService<Ui.Libraries.LibraryDialogs>());

        await panel.RefreshAsync();

        Assert.Equal(["Library", "Collections", "Saved searches", "Saved", "Folders"], panel.Sections.Select(section => section.Title));
        Assert.Equal(1, Assert.Single(panel.Sections[3].Entries).Count);
    }

    [Fact]
    public async Task DuplicatesEntry_ShowsTheOpenGroupCount_AndSwapsTheBrowserForTheView()
    {
        await CreateLibraryAsync();
        // The excluded item shares a millisecond with the others, so by ID order it can land in the first two: pick twins that can form a group.
        var items = (await Library.Items.GetSummariesAsync(0, 10, Token)).Where(item => item.Status != MediaItemStatus.Excluded).ToList();
        var twins = await Library.Items.GetByIdsAsync([items[0].Id, items[1].Id], Token);
        foreach (var twin in twins)
        {
            twin.SetHashes(twin.Hashes with { ContentHash = 42 });
            await Library.Items.UpdateAsync(twin, Token);
        }

        while (await Library.Duplicates.ReconcileAsync(100, DateTimeOffset.UtcNow, Token) is { Hashes: > 0 })
        {
        }

        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        var regions = app.Services.GetRequiredService<ShellRegions>();
        var grid = new StubPage();
        regions.Browser = grid;
        await panel.ActivateAsync();
        var entry = panel.Sections[0].Entries.Single(candidate => candidate.Key == LibraryNavigation.DuplicatesKey);

        Assert.Equal(1, entry.Count);
        Assert.Equal("1", entry.CountText);

        panel.Select(entry);
        Assert.Same(app.Services.GetRequiredService<DuplicatesViewModel>(), regions.Browser);
        Assert.True(entry.IsSelected);
        Assert.False(panel.Sections[0].Entries[1].IsSelected);

        // Picking a scope entry brings the browser back, and leaving the page doesn't reset the browser's scope.
        panel.Select(panel.Sections[0].Entries[3]);
        Assert.Same(grid, regions.Browser);
        Assert.Equal(BrowseScope.Favorites, Source.Scope);
        Assert.False(entry.IsSelected);
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private static NavigationEntry Entry(NavigationPanelViewModel panel, string label) =>
        panel.Sections.Single(section => section.Key == FolderNavigation.SectionKey).Entries.Single(entry => entry.Label == label);

    private static MediaItem Item(IndexedFolder folder, string path, DateTimeOffset? importedAt = null)
    {
        var now = DateTimeOffset.UtcNow;
        var item = MediaItem.Discover(folder.Id, RelativePath.From(path), MediaType.Image, 1, now, now, null, importedAt ?? now);
        item.ChangeStatus(MediaItemStatus.Pending, now);
        return item;
    }

    private async Task<(IndexedFolder Photos, IndexedFolder Videos)> CreateLibraryAsync()
    {
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), Token);
        var photos = IndexedFolder.Create(Library.Library.Id, Path.Combine(app.Root, "photos"), Path.Combine(app.Root, "photos"), DateTimeOffset.UtcNow);
        var videos = IndexedFolder.Create(Library.Library.Id, Path.Combine(app.Root, "videos"), Path.Combine(app.Root, "videos"), DateTimeOffset.UtcNow);
        await Library.Folders.AddAsync(photos, Token);
        await Library.Folders.AddAsync(videos, Token);
        var excluded = Item(photos, "2024/excluded.jpg");
        excluded.ChangeStatus(MediaItemStatus.Excluded, DateTimeOffset.UtcNow);
        await Library.Items.AddRangeAsync(
            [
                Item(photos, "top.jpg", DateTimeOffset.UtcNow.AddDays(-30)),
                Item(photos, "2024/a.jpg"),
                Item(photos, "2024/trip/b.jpg"),
                Item(photos, "2024/trip/c.jpg"),
                excluded,
                Item(videos, "v1.mp4"),
                Item(videos, "v2.mp4"),
            ],
            Token);
        return (photos, videos);
    }

    private sealed class StubPage : Ui.ViewModels.ViewModelBase;

    private sealed class TestContributor : INavigationContributor
    {
        public NavigationSection Section { get; } = new("saved", "Saved", order: 70);

        public Task RefreshAsync(CancellationToken cancellationToken)
        {
            NavigationEntry.Merge(Section.Entries, [new NavigationEntry("one", "Saved search", "Icon.Search", BrowseScope.All) { Count = 1 }]);
            return Task.CompletedTask;
        }
    }
}
