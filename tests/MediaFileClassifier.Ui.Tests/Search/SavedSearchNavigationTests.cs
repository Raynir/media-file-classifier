using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Logging;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Search;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.SavedSearches;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.Ui.Views.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.SavedSearches.SaveSearch;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Tests.Search;

/// <summary>
/// The Saved searches section of the navigation panel (E09-S09-T03): entries A–Z, opening and forgetting, the context menu,
/// and the live counts (DNEW-6) against an in-memory store of saved searches.
/// </summary>
public sealed class SavedSearchNavigationTests
{
    private readonly Localizer localizer = TestLocalizer.EnUs();

    [Fact]
    public Task Section_ListsTheSearchesAToZ_WithTheirIcons_AndAMutedRowWhenThereAreNone() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);

        await app.Navigation.RefreshAsync(CancellationToken.None);

        Assert.Equal((SavedSearchNavigation.SectionKey, "Saved searches", 60), (app.Navigation.Section.Key, app.Navigation.Section.Title, app.Navigation.Section.Order));
        var empty = Assert.Single(app.Navigation.Section.Entries);
        Assert.True(empty.IsMuted);
        Assert.False(empty.IsSelectable);
        Assert.Equal("No saved searches yet. Use the star in the search bar.", empty.Label);

        app.Sender.Add("red cars", Text("red cars"));
        app.Sender.Add("Like sea", new SearchDefinition(string.Empty, FilterState.Empty, SortChoice.SearchDefault, Image: Picture("sea.jpg")));
        app.Sender.Add("alike", new SearchDefinition(string.Empty, FilterState.Empty, SortChoice.SearchDefault, Similar: new SimilarSource(Id<MediaItem>.New(), "IMG_1.jpg")));
        await app.Navigation.RefreshAsync(CancellationToken.None);
        Advance(app, TimeSpan.FromSeconds(3));
        await app.Navigation.Counting;

        var entries = app.Navigation.Section.Entries;
        Assert.Equal(["alike", "Like sea", "red cars"], entries.Select(entry => entry.Label));
        Assert.Equal(["Icon.Search", "Icon.Image", "Icon.Search"], entries.Select(entry => entry.IconKey));

        // Image and "find similar" searches have no count (D277, D279); their tooltip says what they look for.
        Assert.Equal([null, null, "8"], entries.Select(entry => entry.CountText));
        Assert.Equal("alike · Similar to IMG_1.jpg", entries[0].ToolTip);
        Assert.Equal("Like sea · sea.jpg", entries[1].ToolTip);
        Assert.Equal(["Saved search alike", "Saved search Like sea", "Saved search red cars, 8 items"], entries.Select(entry => entry.AutomationName));
        Assert.All(entries, entry => Assert.True(entry.IsSelectable));
    });

    [Fact]
    public Task Counts_ShowAnEllipsisWhileCounting_ThenTheNumber_AndScreenReadersHearBoth() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        app.Sender.Add("beach", Text("beach"));
        app.Sender.Add("one", Text("x"));
        using var gate = new SemaphoreSlim(0);
        app.Sender.CountGate = gate;

        // The first listing of a library counts at once, on the thread pool.
        await app.Navigation.RefreshAsync(CancellationToken.None);
        var (beach, one) = (app.Navigation.Section.Entries[0], app.Navigation.Section.Entries[1]);

        Assert.Equal(["…", "…"], app.Navigation.Section.Entries.Select(entry => entry.CountText));
        Assert.Equal("Saved search beach, counting", beach.AutomationName);
        gate.Release(2);
        await app.Navigation.Counting;

        Assert.Equal(("5", "1"), (beach.CountText, one.CountText));
        Assert.Equal("Saved search beach, 5 items", beach.AutomationName);
        Assert.Equal("Saved search one, 1 item", one.AutomationName);
        Assert.Equal("beach · 5", beach.ToolTip);
    });

    [Fact]
    public Task Counts_RunThreeSecondsAfterTheLastChange_AndKeepTheOldNumberMeanwhile() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        app.Sender.Add("beach", Text("beach"));
        await app.Navigation.RefreshAsync(CancellationToken.None);
        await app.Navigation.Counting;
        var beach = app.Navigation.Section.Entries[0];
        Assert.Equal(1, app.Sender.CountRequests);

        // Items change (the panel refreshes at most once a second): each change starts the wait again.
        app.Sender.CountOf = _ => 40;
        await app.Navigation.RefreshAsync(CancellationToken.None);
        Advance(app, TimeSpan.FromSeconds(2));
        await app.Navigation.RefreshAsync(CancellationToken.None);
        Advance(app, TimeSpan.FromSeconds(2));
        Assert.Equal(1, app.Sender.CountRequests);
        Assert.Equal("5", beach.CountText);

        Advance(app, TimeSpan.FromSeconds(1));
        await app.Navigation.Counting;

        Assert.Equal(2, app.Sender.CountRequests);
        Assert.Equal("40", beach.CountText);
    });

    [Fact]
    public Task Counts_ANewerRunCancelsAStaleOne_WhoseResultNeverShows() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        app.Sender.Add("beach", Text("beach"));
        app.Sender.Add("cars", Text("cars"));
        using var gate = new SemaphoreSlim(0);
        app.Sender.CountGate = gate;
        app.Sender.CountOf = _ => 5;
        await app.Navigation.RefreshAsync(CancellationToken.None);
        var stale = app.Navigation.Counting;
        var beach = app.Navigation.Section.Entries[0];
        List<int?> shown = [];
        beach.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NavigationEntry.Count))
            {
                shown.Add(beach.Count);
            }
        };
        await TestWait.UntilAsync(() => app.Sender.CountRequests == 1, () => "app.Sender.CountRequests == 1");

        app.Sender.CountOf = _ => 9;
        app.Navigation.RecountNow();
        gate.Release(10);
        await stale;
        await app.Navigation.Counting;

        Assert.Equal([9], shown);
        Assert.Equal(["9", "9"], app.Navigation.Section.Entries.Select(entry => entry.CountText));
    });

    [Fact]
    public Task Counts_WhenOneFails_ShowADash_WithTheReasonInTheTooltip() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        app.Sender.Add("beach", Text("beach"));
        app.Sender.CountFailure = new InvalidOperationException("disk gone");

        await app.Navigation.RefreshAsync(CancellationToken.None);
        await app.Navigation.Counting;

        var beach = app.Navigation.Section.Entries[0];
        Assert.Equal("–", beach.CountText);
        Assert.Equal("beach · Couldn't count this search.", beach.ToolTip);
        Assert.Equal("Saved search beach, couldn't count", beach.AutomationName);

        app.Sender.CountFailure = null;
        app.Navigation.RecountNow();
        await app.Navigation.Counting;
        Assert.Equal(("5", "beach · 5"), (beach.CountText, beach.ToolTip));
    });

    [Fact]
    public Task Counts_TurnedOffInSettings_ShowNothingAndRunNoSearch_AndTurningThemOnCountsAtOnce() => TestApp.RunAsync(async () =>
    {
        var settings = new InMemorySettingsStore();
        settings.SetValue(SavedSearchNavigation.ShowCounts, false);
        var app = new App(localizer, settings);
        app.Sender.Add("beach", Text("beach"));

        await app.Navigation.RefreshAsync(CancellationToken.None);
        var beach = app.Navigation.Section.Entries[0];

        Assert.Null(beach.CountText);
        Assert.Equal("Saved search beach", beach.AutomationName);
        Assert.Equal(0, app.Sender.CountRequests);

        settings.SetValue(SavedSearchNavigation.ShowCounts, true);
        await app.Navigation.Counting;
        Assert.Equal("5", beach.CountText);

        settings.SetValue(SavedSearchNavigation.ShowCounts, false);
        Assert.Null(beach.CountText);
    });

    [Fact]
    public Task Open_ShowsTheWholeLibrary_AndRunsTheSearch_AndPickingAnotherEntryForgetsIt() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        var id = app.Sender.Add("beach", Text("beach"));
        await app.Navigation.RefreshAsync(CancellationToken.None);
        var beach = app.Navigation.Section.Entries[0];
        app.Items.Scope = new FolderScope(Id<Domain.Libraries.IndexedFolder>.New());

        beach.Open!();
        await TestWait.UntilAsync(() => app.Manager.Opened is not null, () => "app.Manager.Opened is not null");
        beach.IsSelected = true;

        Assert.Equal(BrowseScope.All, app.Items.Scope);
        Assert.Equal(id, app.Manager.Opened!.Id);
        Assert.Equal("beach", app.Shown?.Text);

        // Another entry of the panel is picked: the star is no longer tied to the saved search.
        beach.IsSelected = false;
        Assert.Null(app.Manager.Opened);
    });

    [Fact]
    public Task ContextMenu_RenamesWithF2_DeletesWithDelete_AndUpdatesOnlyTheOpenedEntry() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        var beachId = app.Sender.Add("beach", Text("beach"));
        app.Sender.Add("cars", Text("cars"));
        await app.Navigation.RefreshAsync(CancellationToken.None);
        var (beach, cars) = (app.Navigation.Section.Entries[0], app.Navigation.Section.Entries[1]);

        Assert.Equal(["Open", "Rename…", "Update with current search", "Delete…"], beach.Actions.Select(action => action.Label));
        Assert.Equal([null, Key.F2, null, Key.Delete], beach.Actions.Select(action => action.Key));
        Assert.All(app.Navigation.Section.Entries, entry => Assert.False(entry.Actions[2].Command.CanExecute(null)));

        await app.Manager.OpenAsync(beachId);
        Assert.True(beach.Actions[2].Command.CanExecute(null));
        Assert.False(cars.Actions[2].Command.CanExecute(null));
        app.Current = Text("beach 2024");
        beach.Actions[2].Command.Execute(null);
        await TestWait.UntilAsync(() => app.Sender.Find(beachId)?.Search.Text == "beach 2024", () => "app.Sender.Find(beachId)?.Search.Text == 'beach 2024'");

        app.Dialogs.OnName = async dialog =>
        {
            dialog.Name = "Beach trips";
            await dialog.ConfirmCommand.ExecuteAsync(null);
        };
        beach.Actions[1].Command.Execute(null);
        await TestWait.UntilAsync(() => app.Navigation.Section.Entries.Any(entry => entry.Label == "Beach trips"), () => "app.Navigation.Section.Entries.Any(entry => entry.Label == 'Beach trips')");
        Assert.Same(beach, app.Navigation.Section.Entries[0]);

        app.Dialogs.DeleteAnswer = true;
        cars.Actions[3].Command.Execute(null);
        await TestWait.UntilAsync(() => app.Navigation.Section.Entries.Count == 1, () => "app.Navigation.Section.Entries.Count == 1");
        Assert.Equal("Beach trips", Assert.Single(app.Navigation.Section.Entries).Label);
    });

    [Fact]
    public Task UpdatingWithAnotherKindOfSearch_ChangesTheIcon_AndDropsTheCount() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        var id = app.Sender.Add("beach", Text("beach"));
        await app.Navigation.RefreshAsync(CancellationToken.None);
        await app.Navigation.Counting;
        var beach = app.Navigation.Section.Entries[0];
        await app.Manager.OpenAsync(id);

        await app.Manager.UpdateAsync(new SearchDefinition(string.Empty, FilterState.Empty, SortChoice.SearchDefault, Image: Picture("sea.jpg")));
        await TestWait.UntilAsync(() => beach.IconKey == "Icon.Image", () => "beach.IconKey == 'Icon.Image'");

        Assert.Same(beach, app.Navigation.Section.Entries[0]);
        Assert.Null(beach.CountText);
        Assert.Equal("Saved search beach", beach.AutomationName);
    });

    [Fact]
    public Task PanelView_NamesEachEntryWithItsCount_AndLogsNoBindingWarnings() => TestApp.RunAsync(async () =>
    {
        var warnings = new List<string>();
        var previous = Logger.Sink;
        Logger.Sink = new SavedSearchUiTests.WarningSink(warnings);
        await using var services = TestServices.Build(fullStack: true, configure: collection => collection.AddSearch());
        try
        {
            var sender = services.Services.GetRequiredService<ISender>();
            await sender.Send(new CreateLibraryCommand("Family", services.Root), TestContext.Current.CancellationToken);
            await sender.Send(new SaveSearchCommand("beach", Text("beach")), TestContext.Current.CancellationToken);
            var panel = services.Services.GetRequiredService<NavigationPanelViewModel>();
            await panel.ActivateAsync();
            await services.Services.GetRequiredService<SavedSearchNavigation>().Counting;
            var window = new Window { Width = 300, Height = 700, Content = new NavigationPanelView { DataContext = panel } };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var names = window.GetVisualDescendants().OfType<TreeViewItem>().Select(AutomationProperties.GetName).ToList();
            Assert.Contains("Saved searches", names);
            Assert.Contains("Saved search beach, 0 items", names);

            // The row's tooltip is the text object, which the view's template shows wrapped.
            var beachRow = window.GetVisualDescendants().OfType<TreeViewItem>().First(item => AutomationProperties.GetName(item) == "Saved search beach, 0 items")
                .GetVisualDescendants().OfType<DockPanel>().First(row => ToolTip.GetTip(row) is not null);
            Assert.Equal("beach · 0", Assert.IsType<NavigationToolTip>(ToolTip.GetTip(beachRow)).Text);
            ToolTip.SetIsOpen(beachRow, true);
            Dispatcher.UIThread.RunJobs();
            var shown = window.GetVisualDescendants().OfType<TextBlock>().Concat(beachRow.GetLogicalDescendants().OfType<TextBlock>()).ToList();
            Assert.Contains(shown, text => text is { Text: "beach · 0", TextWrapping: TextWrapping.Wrap });
            ToolTip.SetIsOpen(beachRow, false);
            Assert.Contains("All media", names);

            // The rail names its buttons the same way.
            services.Services.GetRequiredService<ShellLayout>().Navigation.IsCollapsed = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Saved search beach, 0 items", window.GetVisualDescendants().OfType<Button>().Select(AutomationProperties.GetName));
            window.Close();
        }
        finally
        {
            Logger.Sink = previous;
        }

        Assert.True(warnings.Count == 0, string.Join(Environment.NewLine, warnings));
    });

    [Theory]
    [InlineData("", false)]
    [InlineData("beach · 0", true)]
    public Task ToolTipTemplate_ShowsTheTextBlock_OnlyWhenThereIsText(string text, bool textShown) => TestApp.RunAsync(() =>
    {
        using var picture = new WriteableBitmap(new PixelSize(40, 30), new Vector(96, 96), PixelFormat.Bgra8888);
        var tip = new NavigationToolTip(text, picture);
        var view = new NavigationPanelView();
        var content = new ContentControl { Content = tip, ContentTemplate = view.DataTemplates.First(template => template.Match(tip)) };
        var window = new Window { Width = 300, Height = 300, Content = content };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var image = content.GetVisualDescendants().OfType<Image>().Single();
        var block = content.GetVisualDescendants().OfType<TextBlock>().Single(candidate => candidate.Text == text);
        Assert.True(image.IsEffectivelyVisible);
        Assert.Equal(textShown, block.IsVisible);

        // A picture alone fills the tooltip: no spacing for the empty text below it.
        var stack = content.GetVisualDescendants().OfType<StackPanel>().First();
        Assert.Equal(textShown ? image.Bounds.Height + stack.Spacing + block.Bounds.Height : image.Bounds.Height, stack.DesiredSize.Height);
        window.Close();
    });

    [Fact]
    public Task ToolTip_IsOnlyOffered_WhenThereIsSomethingToShow() => TestApp.RunAsync(async () =>
    {
        var plain = new NavigationEntry("plain", string.Empty, "Icon.Search", scope: null);
        var named = new NavigationEntry("named", "beach", "Icon.Search", scope: null);
        Assert.Null(plain.ToolTipContent);
        Assert.Equal("beach", named.ToolTipContent?.Text);

        plain.ToolTipText = "A long saved search name";
        Assert.Equal("A long saved search name", plain.ToolTipContent?.Text);
        plain.ToolTipText = null;
        Assert.Null(plain.ToolTipContent);
        await Task.CompletedTask;
    });

    [Fact]
    public Task FindSimilarEntry_ShowsItsItemInTheTooltip_AndLetsGoOfItWhenDeleted() => TestApp.RunAsync(async () =>
    {
        var cache = new FakeThumbnailCache();
        using var bitmaps = new ThumbnailBitmapCache();
        var item = Id<MediaItem>.New();
        cache.Files[(item, ThumbnailSize.Small)] = SampleMedia.JpegWithExif;
        var app = new App(localizer, thumbnails: new ThumbnailLoader(new FakeBrowserSession(), cache, bitmaps));
        var id = app.Sender.Add("alike", new SearchDefinition(string.Empty, FilterState.Empty, SortChoice.SearchDefault, Similar: new SimilarSource(item, "IMG_1.jpg", DateTimeOffset.UnixEpoch)));
        app.Sender.Add("beach", Text("beach"));

        await app.Navigation.RefreshAsync(CancellationToken.None);

        var (alike, beach) = (app.Navigation.Section.Entries[0], app.Navigation.Section.Entries[1]);
        Assert.NotNull(alike.ToolTipImage);
        Assert.Null(beach.ToolTipImage);

        app.Sender.Saved.RemoveAll(saved => saved.Id == id);
        await app.Navigation.RefreshAsync(CancellationToken.None);
        Assert.Null(alike.ToolTipImage);
        Assert.Null(alike.ToolTipImageKey);
    });

    [Fact]
    public Task FindSimilarEntry_WhoseItemPictureFailsToLoad_IsTriedAndLoggedOnce_NotOnEveryRefresh() => TestApp.RunAsync(async () =>
    {
        var session = new FailingSession();
        using var bitmaps = new ThumbnailBitmapCache();
        var logger = new WarningCounter();
        var app = new App(localizer, thumbnails: new ThumbnailLoader(session, new FakeThumbnailCache(), bitmaps), logger: logger);
        app.Sender.Add("alike", new SearchDefinition(string.Empty, FilterState.Empty, SortChoice.SearchDefault, Similar: new SimilarSource(Id<MediaItem>.New(), "IMG_1.jpg", DateTimeOffset.UnixEpoch)));

        await app.Navigation.RefreshAsync(CancellationToken.None);
        await app.Navigation.RefreshAsync(CancellationToken.None);
        await app.Navigation.RefreshAsync(CancellationToken.None);

        Assert.Equal((1, 1), (session.Reads, logger.Warnings));
        Assert.Null(app.Navigation.Section.Entries[0].ToolTipImage);
    });

    [Fact]
    public Task Counts_ForTwentySearches_DoLittleWorkOnTheUiThread() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        for (var index = 0; index < 20; index++)
        {
            app.Sender.Add($"search {index:D2}", Text(new string('x', index + 1)));
        }

        await app.Navigation.RefreshAsync(CancellationToken.None);
        await app.Navigation.Counting;

        // The searches answer at once, so a run is almost all the work done on the UI thread: an upper bound for it.
        app.Sender.CountOf = saved => saved.Search.Text.Length * 2;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        app.Navigation.RecountNow();
        await app.Navigation.Counting;
        var perUpdate = clock.Elapsed / 20;
        var line = $"Saved search count updates: {perUpdate.TotalMilliseconds:F2} ms each, thread hops included.";
        TestContext.Current.SendDiagnosticMessage(line);
        if (Environment.GetEnvironmentVariable("MFC_SAVED_SEARCH_BENCHMARK_RESULTS") is { Length: > 0 } results)
        {
            await File.AppendAllTextAsync(results, $"{line}{Environment.NewLine}", TestContext.Current.CancellationToken);
        }

        Assert.Equal("40", app.Navigation.Section.Entries[^1].CountText);
        if (TestPerformance.Enabled)
        {
            Assert.True(perUpdate <= TimeSpan.FromMilliseconds(16), $"A count update took {perUpdate.TotalMilliseconds:F2} ms.");
        }
    });

    [Fact]
    public Task Counts_WhenOneSearchTimesOut_ThatOneShowsADash_AndTheRestAreCounted() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        app.Sender.Add("beach", Text("beach"));
        app.Sender.Add("cars", Text("cars"));
        app.Sender.CountOf = saved => saved.Name == "beach" ? throw new TaskCanceledException("timed out") : 7;

        await app.Navigation.RefreshAsync(CancellationToken.None);
        await app.Navigation.Counting;

        Assert.Equal(["–", "7"], app.Navigation.Section.Entries.Select(entry => entry.CountText));
    });

    [Fact]
    public Task UpdatingTheOpenedSearch_DropsItsOldCount_AndCountsTheNewOneAtOnce() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        var id = app.Sender.Add("beach", Text("beach"));
        await app.Navigation.RefreshAsync(CancellationToken.None);
        await app.Navigation.Counting;
        var beach = app.Navigation.Section.Entries[0];
        Assert.Equal("5", beach.CountText);
        await app.Manager.OpenAsync(id);

        app.Sender.CountOf = _ => 2;
        await app.Manager.UpdateAsync(Text("sea"));
        Assert.Equal("…", beach.CountText);
        await app.Navigation.Counting;

        Assert.Equal("2", beach.CountText);
    });

    [Fact]
    public Task OpeningOrClearingASearch_DoesNotRecount_ButANewSearchIsCounted() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        var id = app.Sender.Add("beach", Text("beach"));
        await app.Navigation.RefreshAsync(CancellationToken.None);
        await app.Navigation.Counting;
        var counted = app.Sender.CountRequests;

        await app.Manager.OpenAsync(id);
        app.Manager.Forget();
        Dispatcher.UIThread.RunJobs();
        Advance(app, SavedSearchNavigation.RecountDelay);
        await app.Navigation.Counting;

        Assert.Equal(counted, app.Sender.CountRequests);

        app.Sender.Add("cars", Text("cars"));
        app.Manager.Forget();
        await TestWait.UntilAsync(() => app.Navigation.Section.Entries.Count == 2, () => "two entries");
        Dispatcher.UIThread.RunJobs();
        Advance(app, SavedSearchNavigation.RecountDelay);
        await app.Navigation.Counting;

        Assert.Equal(["5", "4"], app.Navigation.Section.Entries.Select(entry => entry.CountText));
    });

    [Fact]
    public Task AfterDispose_ChangesInTheSavedSearchesAreIgnored() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        var id = app.Sender.Add("beach", Text("beach"));
        await app.Navigation.RefreshAsync(CancellationToken.None);
        await app.Navigation.Counting;
        await app.Manager.OpenAsync(id);
        var requests = app.Sender.CountRequests;

        app.Navigation.Dispose();
        await app.Manager.UpdateAsync(Text("sea"));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(requests, app.Sender.CountRequests);
    });

    private static SearchDefinition Text(string text) => new(text, FilterState.Empty, SortChoice.SearchDefault);

    private static ReferenceImage Picture(string name) => new(new AiImage(new byte[] { 1, 2, 3 }, "image/jpeg", name), name);

    private static void Advance(App app, TimeSpan time)
    {
        app.Clock.Advance(time);
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class FailingSession : ILibrarySession
    {
        public event EventHandler? CurrentChanged
        {
            add { }
            remove { }
        }

        public int Reads { get; private set; }

        public IOpenLibrary? Current
        {
            get
            {
                Reads++;
                throw new IOException("the drive went away");
            }
        }

        public Task SetCurrentAsync(IOpenLibrary? library) => Task.CompletedTask;
    }

    private sealed class WarningCounter : ILogger<SavedSearchNavigation>
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings++;
            }
        }
    }

    private sealed class App
    {
        public App(Localizer localizer, InMemorySettingsStore? settings = null, ThumbnailLoader? thumbnails = null, ILogger<SavedSearchNavigation>? logger = null)
        {
            Items = new LibraryItemsSource(Sender, new FakeBrowserSession(open: false), Clock);
            Manager = new SavedSearchManager(Sender, Dialogs, localizer, new FakeNotifications()) { ShowSearch = search => Shown = search };
            Navigation = new SavedSearchNavigation(Sender, Manager, localizer, settings, new BrowserNavigator(new ServiceCollection().AddSingleton(Items).BuildServiceProvider()), thumbnails: thumbnails, currentSearch: () => Current, clock: Clock, logger: logger);
        }

        public StoreSender Sender { get; } = new();

        public FakeSavedSearchDialogs Dialogs { get; } = new();

        public ManualClock Clock { get; } = new();

        public LibraryItemsSource Items { get; }

        public SavedSearchManager Manager { get; }

        public SavedSearchNavigation Navigation { get; }

        public SearchDefinition? Shown { get; private set; }

        public SearchDefinition Current { get; set; } = Text(string.Empty);
    }
}
