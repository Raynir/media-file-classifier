using Avalonia.Threading;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Search;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Dashboard;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Setup;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Dashboard;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Dashboard;

/// <summary>
/// The dashboard in the app, over a real library: its figures count what a click shows (D1359), and it is the start view
/// only when the setting says so (D1360).
/// </summary>
public sealed class LibraryDashboardTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly TestServices app = TestServices.Build(fullStack: true, configure: services => services.AddSearch());

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryDashboardTests"/> class. The setup wizard was done before, so
    /// it doesn't take the browser's place.
    /// </summary>
    public LibraryDashboardTests()
    {
        Get<ISettingsStore>().SetValue(SetupWizardSettings.Completed, true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ShellRegions Regions => Get<ShellRegions>();

    private DashboardViewModel Dashboard => Get<DashboardViewModel>();

    private NavigationPanelViewModel Panel => Get<NavigationPanelViewModel>();

    private SearchResultSource Results => Get<SearchResultSource>();

    private ILibrarySession Session => Get<ILibrarySession>();

    [Fact]
    public Task EveryFigure_IsWhatItsClickShows() => TestApp.RunAsync(async () =>
    {
        await OpenAsync(await CreateAsync("Family", withItems: true));
        await ShowDashboardAsync();
        var items = Dashboard.Tiles.Single(tile => tile.Id == LibraryDashboard.ItemsId);
        Assert.Equal("6", items.Value);
        Assert.Equal(["3 images", "1 animated", "2 videos"], items.Lines.Select(line => line.Text));
        var missing = Assert.Single(Dashboard.AttentionRows, row => row.Id == LibraryDashboard.MissingId);
        Assert.Equal("1 missing file", missing.Text);

        var indexed = Dashboard.Tiles.Single(tile => tile.Id == ProcessingDashboard.IndexedId);
        Assert.Equal("2", indexed.Value);
        Assert.Equal("33%", indexed.ProgressText);
        var pending = Assert.Single(indexed.Lines);
        Assert.Equal("2 pending", pending.Text);
        var media = Dashboard.Tiles.Single(tile => tile.Id == LibraryDashboard.MediaId);
        Assert.Equal("5 bytes", media.Value);
        Assert.Equal(["2 bytes images", "1 bytes animated", "2 bytes videos"], media.Lines.Select(line => line.Text));

        var data = Dashboard.Tiles.Single(tile => tile.Id == LibraryDashboard.DataId);
        Assert.NotEmpty(data.Value);
        Assert.Equal("database, thumbnails, backups", Assert.Single(data.Lines).Text);

        // A search left from before doesn't narrow what the click shows.
        Results.SetText("beach");
        await TestWait.UntilAsync(() => Regions.Browser is ThumbnailGridViewModel, () => "the search opens the browser");
        foreach (var (open, count) in new (Action Open, int Count)[]
        {
            (items.Open, 6),
            (() => items.Lines[0].OpenCommand.Execute(null), 3),
            (() => items.Lines[1].OpenCommand.Execute(null), 1),
            (() => items.Lines[2].OpenCommand.Execute(null), 2),
            (missing.Open, 1),
            (indexed.Open, 2),
            (() => pending.OpenCommand.Execute(null), 2),
            (() => media.Lines[0].OpenCommand.Execute(null), 3),
            (() => media.Lines[1].OpenCommand.Execute(null), 1),
            (() => media.Lines[2].OpenCommand.Execute(null), 2),
        })
        {
            await ShowDashboardAsync();
            open();

            Assert.IsType<ThumbnailGridViewModel>(Regions.Browser);
            Assert.Equal(LibraryNavigation.AllMediaKey, Panel.SelectedEntry?.Key);
            Assert.Equal(count, await Results.CountAsync(Token));
        }

        // The Media files labels list the largest files first.
        await ShowDashboardAsync();
        media.Lines[2].OpenCommand.Execute(null);
        Assert.Equal(SortChoice.Natural(SortMode.Size), Results.Sort);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TheStartSetting_PicksTheFirstView(bool startOnDashboard) => TestApp.RunAsync(async () =>
    {
        var path = await CreateAsync("Family", withItems: true);
        Get<ISettingsService>().Save(Get<ISettingsService>().Current with { LastLibraryPath = path });
        Assert.False(Get<ISettingsStore>().Get(LibraryStartupSettings.StartOnDashboard));
        Get<ISettingsStore>().SetValue(LibraryStartupSettings.StartOnDashboard, startOnDashboard);

        await StartAsync();

        Assert.Equal(startOnDashboard, Regions.Browser is DashboardViewModel);
        Assert.Equal(!startOnDashboard, Regions.Browser is ThumbnailGridViewModel);
        Assert.Equal(startOnDashboard ? LibraryNavigation.DashboardKey : LibraryNavigation.AllMediaKey, Panel.SelectedEntry?.Key);

        // Either way, the other view is one click away, and the browser comes back.
        await ShowDashboardAsync();
        Panel.SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.AllMediaKey);
        Assert.IsType<ThumbnailGridViewModel>(Regions.Browser);
    });

    [Fact]
    public Task AStartForANotification_OpensNoDashboard() => TestApp.RunAsync(async () =>
    {
        var path = await CreateAsync("Family", withItems: false);
        Get<ISettingsStore>().SetValue(LibraryStartupSettings.StartOnDashboard, true);
        Get<LibraryShell>().StartupLibrary = () => Task.FromResult<string?>(path);

        await StartAsync();

        Assert.IsType<ThumbnailGridViewModel>(Regions.Browser);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnotherLibrary_KeepsTheView(bool dashboard) => TestApp.RunAsync(async () =>
    {
        // The setting is about the startup only.
        Get<ISettingsStore>().SetValue(LibraryStartupSettings.StartOnDashboard, !dashboard);
        var work = await CreateAsync("Work", withItems: false);
        await OpenAsync(await CreateAsync("Family", withItems: true));
        if (dashboard)
        {
            await ShowDashboardAsync();
        }

        await OpenAsync(work);

        Assert.Equal(dashboard, Regions.Browser is DashboardViewModel);
        Assert.Equal(dashboard ? LibraryNavigation.DashboardKey : LibraryNavigation.AllMediaKey, Panel.SelectedEntry?.Key);
        if (dashboard)
        {
            Assert.Equal("Work", Dashboard.LibraryName);
            await TestWait.UntilAsync(() => Dashboard.IsEmpty, () => "the new library has no folders");
        }
    });

    [Fact]
    public Task AFailedSwitch_LeavesTheDashboardAsItWas() => TestApp.RunAsync(async () =>
    {
        await OpenAsync(await CreateAsync("Family", withItems: true));
        await ShowDashboardAsync();

        await Get<LibraryOpener>().OpenAsync(Path.Combine(app.Root, "Gone.mfc"));
        Dispatcher.UIThread.RunJobs();

        Assert.IsType<DashboardViewModel>(Regions.Browser);
        Assert.Equal(LibraryNavigation.DashboardKey, Panel.SelectedEntry?.Key);
        Assert.Equal("Family", Dashboard.LibraryName);
    });

    [Fact]
    public Task SearchingOnTheDashboard_OpensTheBrowser() => TestApp.RunAsync(async () =>
    {
        await OpenAsync(await CreateAsync("Family", withItems: true));
        await ShowDashboardAsync();
        Results.SetFilters(DashboardFilters.Of(MediaType.Video));
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<ThumbnailGridViewModel>(Regions.Browser);
        Assert.Equal(LibraryNavigation.AllMediaKey, Panel.SelectedEntry?.Key);

        // The same search again, with Enter.
        await ShowDashboardAsync();
        Get<SearchBarViewModel>().Submit();
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<ThumbnailGridViewModel>(Regions.Browser);

        // Filters that come back with the library, a cleared search and another order open nothing.
        await ShowDashboardAsync();
        Results.RestoreFilters(DashboardFilters.Of(MediaType.Image));
        Dispatcher.UIThread.RunJobs();
        Results.SetFilters(FilterState.Empty);
        Dispatcher.UIThread.RunJobs();
        Results.SetSort(new SortChoice(SortMode.Name, Descending: false));
        Get<SearchBarViewModel>().Submit();
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<DashboardViewModel>(Regions.Browser);
    });

    // A text typed just before is the browser's search, not one made on the dashboard.
    [Fact]
    public Task ATextStillWaitingToBeSearched_LeavesTheDashboardOpen() => TestApp.RunAsync(async () =>
    {
        await OpenAsync(await CreateAsync("Family", withItems: true));
        Get<SearchBarViewModel>().Text = "beach";
        Assert.Equal(string.Empty, Results.Text);

        await ShowDashboardAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("beach", Results.Text);
        Assert.IsType<DashboardViewModel>(Regions.Browser);
    });

    [Fact]
    public Task TheDetailsPanel_IsAwayOnTheDashboard_AndComesBackAsItWas() => TestApp.RunAsync(async () =>
    {
        await OpenAsync(await CreateAsync("Family", withItems: true));
        var commands = Get<CommandRegistry>();
        var layout = Get<ShellLayout>();
        var (shown, expanded) = (layout.Details.IsShown, layout.Details.IsExpanded);
        Assert.True(Regions.IsDetailsVisible);
        Assert.True(commands[ShellCommands.ToggleDetails].IsEnabled);
        await TestWait.UntilAsync(() => Get<ThumbnailGridViewModel>().Count > 0, () => "the items are counted");
        await Get<SelectionModel>().SelectAllAsync();
        Assert.True(commands[MetadataEditorCommands.Edit].IsApplicable);

        await ShowDashboardAsync();
        Assert.False(Regions.IsDetailsVisible);
        foreach (var id in new[] { ShellCommands.ToggleDetails, ShellCommands.CollapseDetails, ShellCommands.DetailsExpanded })
        {
            Assert.Equal("The dashboard has no details panel.", commands[id].DisabledReason);
        }

        // The browser's selection is still there, but its editor can't be seen.
        await commands[MetadataEditorCommands.Edit].ExecuteAsync();
        Assert.False(commands[MetadataEditorCommands.Edit].IsApplicable);
        Assert.True(commands[ShellCommands.ToggleNavigation].IsEnabled);
        Assert.Equal((shown, expanded), (layout.Details.IsShown, layout.Details.IsExpanded));

        Get<BrowserNavigator>().ShowResults();
        Assert.True(Regions.IsDetailsVisible);
        Assert.True(commands[ShellCommands.ToggleDetails].IsEnabled);
    });

    [Fact]
    public Task TheCommand_OpensTheDashboard_OnlyWithALibrary() => TestApp.RunAsync(async () =>
    {
        var command = Get<CommandRegistry>()[NavigationCommands.ShowDashboard];
        _ = Get<LibraryShell>();
        Assert.False(command.IsEnabled);

        await OpenAsync(await CreateAsync("Family", withItems: false));
        Assert.True(command.IsEnabled);
        await command.ExecuteAsync();

        Assert.IsType<DashboardViewModel>(Regions.Browser);
        Assert.Equal(LibraryNavigation.DashboardKey, Panel.SelectedEntry?.Key);
        Assert.Same(Panel.Sections[0].Entries[0], Panel.SelectedEntry);
    });

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private T Get<T>()
        where T : notnull => app.Services.GetRequiredService<T>();

    private async Task<string> CreateAsync(string name, bool withItems)
    {
        await using var library = await Get<ILibraryStore>().CreateAsync(app.Root, name, Token);
        if (withItems)
        {
            var folder = IndexedFolder.Create(library.Library.Id, "Photos", Path.Combine(app.Root, "Photos"), Now);
            await library.Folders.AddAsync(folder, Token);
            await library.Items.AddRangeAsync(
                [
                    Item(folder, "a.jpg", MediaType.Image, MediaItemStatus.Indexed),
                    Item(folder, "b.jpg", MediaType.Image),
                    Item(folder, "gone.jpg", MediaType.Image, MediaItemStatus.Missing),
                    Item(folder, "excluded.jpg", MediaType.Image, MediaItemStatus.Excluded),
                    Item(folder, "c.gif", MediaType.AnimatedImage, MediaItemStatus.Indexed),
                    Item(folder, "d.mp4", MediaType.Video, MediaItemStatus.Error),
                    Item(folder, "e.mp4", MediaType.Video, MediaItemStatus.Discovered),
                ],
                Token);
        }

        return library.Layout.RootDirectory;
    }

    private static MediaItem Item(IndexedFolder folder, string path, MediaType type, MediaItemStatus status = MediaItemStatus.Pending)
    {
        var item = MediaItem.Discover(folder.Id, RelativePath.From(path), type, 1, Now, Now, null, Now);
        if (status is MediaItemStatus.Indexed or MediaItemStatus.Error)
        {
            item.ChangeStatus(MediaItemStatus.Pending, Now);
        }

        if (status != MediaItemStatus.Discovered)
        {
            item.ChangeStatus(status, Now);
        }

        return item;
    }

    private async Task OpenAsync(string path)
    {
        _ = Get<LibraryShell>();
        await Get<LibraryOpener>().OpenAsync(path);
        await TestWait.UntilAsync(
            () => Session.Current?.Layout.RootDirectory == path && Regions.Browser is ThumbnailGridViewModel or DashboardViewModel,
            () => $"the library shows, now {Regions.Browser}");
        Dispatcher.UIThread.RunJobs();
    }

    private async Task StartAsync()
    {
        var shell = Get<LibraryShell>();
        shell.Start();
        await shell.Started;
        Dispatcher.UIThread.RunJobs();
    }

    private async Task ShowDashboardAsync()
    {
        Panel.SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.DashboardKey);
        await TestWait.UntilAsync(
            () => Dashboard.Tiles.All(tile => tile.IsLoaded) && Dashboard.IsContentShown && Dashboard.IsAttentionShown,
            () => "the dashboard loads");
    }
}
