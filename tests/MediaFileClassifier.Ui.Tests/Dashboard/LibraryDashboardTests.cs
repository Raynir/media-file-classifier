using Avalonia.Threading;
using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.UseCases.Activity;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Duplicates;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Infrastructure.Abstractions.Errors;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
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
using MediaFileClassifier.UseCases.Import;
using MediaFileClassifier.UseCases.Libraries.CheckFolderAvailability;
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

    private readonly FakeBreaker breaker = new();
    private readonly TestServices app;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryDashboardTests"/> class. The setup wizard was done before, so
    /// it doesn't take the browser's place.
    /// </summary>
    public LibraryDashboardTests()
    {
        app = TestServices.Build(fullStack: true, configure: services => services.AddSearch().AddSingleton<IProviderCircuitBreaker>(breaker));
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
        await SeedAttentionAsync();
        await ShowDashboardAsync();
        var items = Dashboard.Tiles.Single(tile => tile.Id == LibraryDashboard.ItemsId);
        Assert.Equal("6", items.Value);
        Assert.Equal(["3 images", "1 animated", "2 videos"], items.Lines.Select(line => line.Text));
        var missing = await RowAsync(LibraryDashboard.MissingId);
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

        await TestWait.UntilAsync(() => Dashboard.AttentionRows.Count == 7, () => $"the rows show: {string.Join(", ", Dashboard.AttentionRows.Select(row => row.Id))}");
        Assert.Equal(
            [
                "1 folder offline",
                "1 item failed",
                "1 missing file",
                "2 items to review",
                "1 item with new suggestions",
                "1 duplicate group",
                "2 items with outdated analysis",
            ],
            Dashboard.AttentionRows.Select(row => row.Text));
        var rows = Dashboard.AttentionRows.ToDictionary(row => row.Id);
        Assert.StartsWith("Photos", rows[LibraryDashboard.OfflineId].Detail, StringComparison.Ordinal);
        Assert.Equal($"{Format.FileSize(1)} could be freed", rows[LibraryDashboard.DuplicatesId].Detail);
        Assert.Equal("Retry", rows[LibraryDashboard.FailedId].Button?.Label);
        Assert.Equal("Analyze", rows[ProcessingDashboard.OutdatedId].Button?.Label);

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
            (rows[LibraryDashboard.FailedId].Open, 1),
            (rows[ProcessingDashboard.OutdatedId].Open, 2),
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
            await UntilCountedAsync(count);
        }

        await ShowDashboardAsync();
        rows[ReviewDashboard.ReviewId].Open();
        Assert.IsType<ReviewPageViewModel>(Regions.Browser);
        Assert.Equal(LibraryNavigation.PendingReviewKey, Panel.SelectedEntry?.Key);
        await TestWait.UntilAsync(() => Get<ReviewGridViewModel>().TotalPending == 2, () => $"pending: {Get<ReviewGridViewModel>().TotalPending}");

        await ShowDashboardAsync();
        rows[ReviewDashboard.SuggestionsId].Open();
        var suggestions = Assert.IsType<RunComparisonViewModel>(Regions.Browser);
        Assert.True(suggestions.IsQueue);
        await suggestions.Loading;

        await ShowDashboardAsync();
        rows[LibraryDashboard.DuplicatesId].Open();
        var duplicates = Assert.IsType<DuplicatesViewModel>(Regions.Browser);
        await TestWait.UntilAsync(() => duplicates.Groups.Count == 1, () => $"groups: {duplicates.Groups.Count}");

        // The Media files labels list the largest files first.
        await ShowDashboardAsync();
        media.Lines[2].OpenCommand.Execute(null);
        Assert.Equal(SortChoice.Natural(SortMode.Size), Results.Sort);
    });

    [Fact]
    public Task TheChart_ShowsTheYears_AndEachBarListsItsItems() => TestApp.RunAsync(async () =>
    {
        await OpenAsync(await CreateAsync("Family", withItems: true));
        var library = Session.Current!;
        var folder = Assert.Single(await library.Folders.GetAllAsync(Token));

        // A wrong date far ahead has its own bar, and years without items keep their place.
        await library.Items.AddRangeAsync([Dated(folder, "old.jpg", 2023), Dated(folder, "wrong.jpg", 2099)], Token);
        await ShowDashboardAsync();

        var chart = await ChartAsync();
        Assert.Equal("Photos and videos by year", Assert.Single(Dashboard.MiddleParts).Heading);
        Assert.Equal(["2023", "2024", "2025", "2026", "Later"], chart.Bars.Select(bar => bar.Label));
        Assert.Equal(["2023: 1 item. Opens them.", "2024: 0 items. Opens them."], chart.Bars.Take(2).Select(bar => bar.AccessibleName));
        Assert.Equal(["", "", "", "6", ""], chart.Bars.Select(bar => bar.Value));
        Assert.Equal(DateChartViewModel.PlotHeight, chart.Bars[3].Height);
        Assert.Equal(0, chart.Bars[1].Height);

        foreach (var (index, count) in new[] { (0, 1), (1, 0), (3, 6), (4, 1) })
        {
            await ShowDashboardAsync();
            chart = await ChartAsync();
            chart.Bars[index].OpenCommand.Execute(null);

            Assert.IsType<ThumbnailGridViewModel>(Regions.Browser);
            await UntilCountedAsync(count);
        }
    });

    [Fact]
    public Task RecentActivity_ShowsTheNewestFive_AndFollowsTheLog() => TestApp.RunAsync(async () =>
    {
        await OpenAsync(await CreateAsync("Family", withItems: true));
        await ShowDashboardAsync();

        // Nothing logged: the part is hidden.
        var part = Assert.Single(Dashboard.EndParts);
        Assert.False(part.IsShown);

        var library = Session.Current!;
        var folder = Assert.Single(await library.Folders.GetAllAsync(Token));
        for (var i = 6; i >= 0; i--)
        {
            var when = Get<TimeProvider>().GetUtcNow().AddDays(-i);
            await library.Activity.AddAsync(
                ActivityEvent.Create(ActivityEventType.FolderAdded, ActivitySeverity.Info, when, $"Folder {i}", folderId: folder.Id), Token);
        }

        Get<ActivityChanges>().Raise();
        var recent = Assert.IsType<RecentActivityViewModel>(part.Content);
        await TestWait.UntilAsync(() => part.IsShown && recent.Rows.Count == ActivityDashboard.Count, () => $"{recent.Rows.Count} entries show");

        Assert.Equal("Yesterday", recent.Rows[1].When);
        Assert.Contains("Folder 0", recent.Rows[0].Detail, StringComparison.Ordinal);
        Assert.Contains("Folder 4", recent.Rows[4].Detail, StringComparison.Ordinal);
        recent.Rows[0].ShowItemsCommand!.Execute(null);
        Assert.IsType<ThumbnailGridViewModel>(Regions.Browser);
    });

    [Fact]
    public Task TheResultsOfAClick_LinkBack_UntilTheFiltersTheSearchOrThePageChange() => TestApp.RunAsync(async () =>
    {
        await OpenAsync(await CreateAsync("Family", withItems: true));
        await ShowDashboardAsync();
        var link = Get<DashboardLink>();
        var items = Dashboard.Tiles.Single(tile => tile.Id == LibraryDashboard.ItemsId);
        Assert.False(link.IsShown);

        items.Open();
        Assert.True(link.IsShown);

        // Another sort shows the same items.
        Results.SetSort(SortChoice.Natural(SortMode.Size));
        Assert.True(link.IsShown);

        foreach (var change in new Action[]
        {
            () => Results.SetText("beach"),
            () => Results.SetFilters(DashboardFilters.Missing),
            () => Panel.SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.PendingReviewKey),
        })
        {
            await ShowDashboardAsync();
            items.Open();
            Assert.True(link.IsShown);
            change();
            await TestWait.UntilAsync(() => !link.IsShown, () => "the link hides");
        }

        await ShowDashboardAsync();
        Dashboard.LastClicked = new DashboardOrigin(LibraryDashboard.ItemsId);
        items.Open();
        link.GoBackCommand.Execute(null);

        Assert.IsType<DashboardViewModel>(Regions.Browser);
        Assert.False(link.IsShown);
        Assert.Equal(LibraryNavigation.DashboardKey, Panel.SelectedEntry?.Key);
        Assert.Equal(new DashboardOrigin(LibraryDashboard.ItemsId), Dashboard.ReturnTo);
    });

    [Fact]
    public Task TheButtons_RunTheirCommands_AndTheRowsFollow() => TestApp.RunAsync(async () =>
    {
        await OpenAsync(await CreateAsync("Family", withItems: true));
        await SeedAttentionAsync();
        await ShowDashboardAsync();
        var indexed = Dashboard.Tiles.Single(tile => tile.Id == ProcessingDashboard.IndexedId);
        Assert.Null(indexed.Button);

        // Paused first, so nothing that the buttons queue runs.
        Get<ProcessingPause>().Pause();
        await TestWait.UntilAsync(() => indexed.Button is not null, () => "the tile offers Resume");
        Assert.Equal("Resume", indexed.Button!.Label);
        Assert.Contains(indexed.Lines, line => line.Text == "Processing paused" && !line.IsLink);

        breaker.Set(Unavailable("LM Studio"));
        var provider = await RowAsync(ProcessingDashboard.ProvidersId);
        Assert.Equal(("LM Studio unavailable", "It isn't answering."), (provider.Text, provider.Detail));
        Assert.Same(provider, Dashboard.AttentionRows[0]);
        provider.Button!.Command.Execute(null);
        Assert.Equal(1, breaker.Checks);
        breaker.Set(Unavailable("LM Studio"), Unavailable("Ollama"));
        await TestWait.UntilAsync(() => provider.Text == "2 AI providers unavailable", () => provider.Text);
        Assert.Null(provider.Detail);
        breaker.Set();
        await TestWait.UntilAsync(() => !Dashboard.AttentionRows.Contains(provider), () => "the provider row goes");

        var failed = await RowAsync(LibraryDashboard.FailedId);
        failed.Button!.Command.Execute(null);
        await UntilQueuedAsync("Retry failed items in ");

        var outdated = await RowAsync(ProcessingDashboard.OutdatedId);
        outdated.Button!.Command.Execute(null);
        await UntilQueuedAsync("Re-index 2 outdated items");

        // The items stay outdated until processed, so a second click would queue them again.
        await TestWait.UntilAsync(() => outdated.Button?.Command.CanExecute(null) == false, () => "Analyze is disabled");
        await TestWait.UntilAsync(() => outdated.Button?.ToolTip == "Re-analysis is already queued.", () => "it says why");
        Assert.IsType<DashboardViewModel>(Regions.Browser);

        indexed.Button!.Command.Execute(null);
        await TestWait.UntilAsync(() => indexed.Button is null, () => "processing resumes");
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

    // A folder that went offline is reported on a timer's thread, and the listeners hear of it one after another: the
    // dashboard's turn can come after it was left, with the browser's new search already there (MFC-1268).
    [Fact]
    public Task AChangeReportedLate_AfterTheDashboardWasLeft_DoesNotCloseItWhenItShowsAgain() => TestApp.RunAsync(async () =>
    {
        await OpenAsync(await CreateAsync("Family", withItems: true));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var reported = new ManualResetEventSlim();
        Results.Changed += (_, _) =>
        {
            // The app reports the offline folder itself too, maybe after the test.
            if (!release.IsSet && !Dispatcher.UIThread.CheckAccess())
            {
                entered.TrySetResult();
                release.Wait(Token);
            }
        };
        await ShowDashboardAsync();
        var report = Task.Run(
            () =>
            {
                Get<FolderStatusChanges>().Raise();
                reported.Set();
            },
            Token);
        await entered.Task.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), Token);

        Get<BrowserNavigator>().ShowResults();
        Results.SetText("beach");
        release.Set();

        // Without running the UI thread's work, so what the report posted comes after the dashboard shows again.
        Assert.True(reported.Wait(TestWait.Scale(TestWait.DefaultTimeout), Token));
        Panel.SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.DashboardKey);
        Dispatcher.UIThread.RunJobs();

        Assert.IsType<DashboardViewModel>(Regions.Browser);
        await report;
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
            Assert.Equal("This page has no details panel.", commands[id].DisabledReason);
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

    // Review, suggestions, duplicates, outdated analysis and an offline folder, on top of the failed and missing items.
    private async Task SeedAttentionAsync()
    {
        var library = Session.Current!;
        var model = ModelRegistration.Create("local", "llava", "1", null, null, Now);
        await library.Models.AddAsync(model, Token);
        var items = (await library.Items.GetSummariesByIdsAsync(await library.Items.GetFilteredIdsAsync(new MediaItemFilter(), Token), Token))
            .ToDictionary(item => item.FileName, item => item.Id);
        await StoreRunAsync(items["a.jpg"], model, "Beach", staged: false);
        await StoreRunAsync(items["c.gif"], model, "Dog", staged: false);
        await StoreRunAsync(items["a.jpg"], model, "Beach day", staged: true);

        // Its directory doesn't exist, as if its drive were unplugged.
        var photos = Assert.Single(await library.Folders.GetAllAsync(Token));
        photos.MarkOffline(Now);
        await library.Folders.UpdateAvailabilityAsync(photos, Token);

        while (await library.Duplicates.ReconcileAsync(100, Now, Token) is { Hashes: > 0 })
        {
        }
    }

    private async Task StoreRunAsync(Id<MediaItem> itemId, ModelRegistration model, string title, bool staged)
    {
        var run = AnalysisRun.Start(itemId, AnalyzerKeys.Describer, model, "p1", Now);
        run.Complete(Now);
        var values = new[] { AiFieldValue.For(run, DescriptiveField.Title, FieldValue.FromText(title), null, Now) };
        var state = AnalyzerState.Done(itemId, AnalyzerKeys.Describer, run.Id, Now);
        var analyzers = Session.Current!.AnalyzerStates;
        if (staged)
        {
            await analyzers.StageRunAsync(run, values, [], state, Token);
        }
        else
        {
            await analyzers.ApplyRunAsync(run, values, [], 1, state, Token);
        }
    }

    private static ProviderCircuitStatus Unavailable(string name) => new(name, name, "It isn't answering.", Now, IsConfiguration: false);

    // Waits for a job whose description starts like this: processing is paused, so it stays queued.
    private async Task UntilQueuedAsync(string description)
    {
        async Task<bool> IsQueuedAsync() =>
            (await Session.Current!.Jobs.GetUnfinishedJobsAsync(Token)).Any(job => job.Description.StartsWith(description, StringComparison.Ordinal));

        var queued = IsQueuedAsync();
        await TestWait.UntilAsync(
            () =>
            {
                if (queued is { IsCompletedSuccessfully: true, Result: false })
                {
                    queued = IsQueuedAsync();
                }

                return queued is { IsCompletedSuccessfully: true, Result: true };
            },
            () => $"a job '{description}' is queued");
    }

    // Counts until it fits: the offline folder is reported on a timer a moment after the library opened, and a count it
    // interrupts gives 0, as the browser then counts again (MFC-1268).
    private Task UntilCountedAsync(int count) =>
        TestWait.UntilAsync(Results.CountAsync, found => found == count, found => $"{count} results, saw {found}");

    private async Task<AttentionRow> RowAsync(string id)
    {
        await TestWait.UntilAsync(() => Dashboard.AttentionRows.Any(row => row.Id == id), () => $"the row {id} shows");
        return Dashboard.AttentionRows.Single(row => row.Id == id);
    }

    private async Task<DateChartViewModel> ChartAsync()
    {
        var chart = Assert.IsType<DateChartViewModel>(Assert.Single(Dashboard.MiddleParts).Content);
        await TestWait.UntilAsync(() => Dashboard.MiddleParts[0].IsShown && chart.Bars.Count > 0, () => "the chart shows");
        return chart;
    }

    private static MediaItem Dated(IndexedFolder folder, string path, int year)
    {
        var date = new DateTimeOffset(year, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var item = MediaItem.Discover(folder.Id, RelativePath.From(path), MediaType.Image, 1, date, date, null, Now);
        item.ChangeStatus(MediaItemStatus.Pending, Now);
        return item;
    }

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
        if (path is "a.jpg" or "b.jpg")
        {
            // Two copies of one file, for the duplicates row.
            item.SetHashes(item.Hashes with { ContentHash = 42 });
        }

        if (status is MediaItemStatus.Indexed or MediaItemStatus.Error)
        {
            item.ChangeStatus(MediaItemStatus.Pending, Now);
        }

        if (status == MediaItemStatus.Error)
        {
            item.MarkFailed(new MediaItemError(ImportStages.Fingerprint, null, IsPermanent: false), "It failed.", Now);
        }
        else if (status != MediaItemStatus.Discovered)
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

    private sealed class FakeBreaker : IProviderCircuitBreaker
    {
        public event EventHandler? Changed;

        public IReadOnlyList<ProviderCircuitStatus> OpenCircuits { get; private set; } = [];

        public int Checks { get; private set; }

        public void Set(params ProviderCircuitStatus[] circuits)
        {
            OpenCircuits = circuits;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public bool IsOpen(string providerId) => OpenCircuits.Any(status => status.ProviderId == providerId);

        public void RecordSuccess(string providerId)
        {
        }

        public bool RecordFailure(ClassifiedError error) => false;

        public Task CheckNowAsync(CancellationToken cancellationToken = default)
        {
            Checks++;
            return Task.CompletedTask;
        }
    }
}
