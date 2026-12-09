#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Collections;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Collections.CreateCollection;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Collections;

/// <summary>
/// The header and the scoped search of an open collection (E11-S03-T01, D701) over a real library in a temporary folder.
/// </summary>
public sealed class CollectionHeaderTests : IAsyncDisposable
{
    private readonly FakeCollectionDialogs dialogs = new();
    private readonly TestServices app;

    public CollectionHeaderTests()
    {
        app = TestServices.Build(configure: services =>
        {
            services.AddSingleton<ICollectionDialogs>(dialogs);

            // The search filters read the analysis providers; none are needed here.
            services.AddSingleton<IAiProviderRegistry>(new AiProviderRegistry([], TimeProvider.System));
        });
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IOpenLibrary Library => app.Services.GetRequiredService<ILibrarySession>().Current!;

    private ISender Sender => app.Services.GetRequiredService<ISender>();

    private CollectionHeaderViewModel Header => app.Services.GetRequiredService<CollectionHeaderViewModel>();

    private SearchResultSource Results => app.Services.GetRequiredService<SearchResultSource>();

    private LibraryItemsSource Browse => app.Services.GetRequiredService<LibraryItemsSource>();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task Opening_ShowsTheNameAndCounts_AndTheSearchPlaceholderNamesTheCollection()
    {
        var panel = await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        await CreateAsync("Wedding", ids.Take(2).ToList());
        await Header.RefreshAsync();
        Header.SetShownCount(2);

        Assert.True(Header.IsVisible);
        Assert.Equal("Wedding", Header.Name);
        Assert.Equal("2 items", Header.Subtitle);
        Assert.Equal("Search in Wedding", Header.PlaceholderText);
        Assert.Equal("Search in Wedding", SearchBar.PlaceholderText);
        Assert.False(Header.IsScopeChipVisible);

        panel.SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.AllMediaKey);
        await Header.RefreshAsync();

        Assert.False(Header.IsVisible);
        Assert.Equal("Search", Header.PlaceholderText);
    }

    [Fact]
    public async Task Subtitle_CountsTheMissingItems()
    {
        await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        await CreateAsync("Wedding", ids);
        var item = (await Library.Items.GetByIdsAsync([ids[0]], Token)).Single();
        item.ChangeStatus(MediaItemStatus.Missing, DateTimeOffset.UtcNow);
        await Library.Items.UpdateAsync(item, Token);
        await Header.RefreshAsync();
        Header.SetShownCount(3);

        Assert.Equal("3 items · 1 missing", Header.Subtitle);
    }

    [Fact]
    public async Task Searching_InsideACollection_ShowsTheScopeChip_AndTheLinkKeepsTheSearch()
    {
        var panel = await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        await CreateAsync("Wedding", ids.Take(2).ToList());

        Results.SetText("jpg");
        await Header.RefreshAsync();

        Assert.True(Header.IsScopeChipVisible);
        Assert.Equal("In: Wedding", Header.ChipText);

        // The link goes to All media with the same search.
        Header.SearchWholeLibraryCommand.Execute(null);

        Assert.Equal(BrowseScope.All, Browse.Scope);
        Assert.Equal("jpg", Results.Text);
        Assert.Same(panel.SelectedEntry, panel.Sections.SelectMany(section => section.Entries).Single(entry => entry.IsSelected));
    }

    [Fact]
    public async Task DeletingTheOpenCollection_ReturnsTheBrowserToAllMedia()
    {
        var panel = await OpenPanelAsync();
        await CreateAsync("Wedding", null);
        await Header.RefreshAsync();
        var id = Header.CollectionId!.Value;
        dialogs.DeleteAnswer = true;

        await app.Services.GetRequiredService<CollectionManager>().DeleteAsync(id, "Wedding");
        await Header.RefreshAsync();

        Assert.Equal(BrowseScope.All, Browse.Scope);
        Assert.False(Header.IsVisible);
        Assert.NotNull(panel.SelectedEntry);
    }

    [Fact]
    public async Task EmptyCollection_ShowsItsOwnMessage_NotTheLibraryOne_AndOtherScopesKeepThePlainOne()
    {
        var panel = await OpenPanelAsync();
        var source = new FakeResultSource(0);
        var loader = new ThumbnailLoader(new FakeBrowserSession(), new FakeThumbnailCache(), new ThumbnailBitmapCache());
        var grid = new ThumbnailGridViewModel(source, loader, new FakeItemOpener(), new FakeJobSystem(), new FakeTileSizeSender(), new SelectionModel(() => source), header: Header);
        await grid.ActivateAsync();

        await CreateAsync("Wedding", null);
        await Header.RefreshAsync();

        Assert.True(grid.ShowsEmptyCollection);
        Assert.False(grid.ShowsPlainEmpty);
        var localizer = app.Services.GetRequiredService<Localizer>();
        Assert.StartsWith("This collection is empty. Drag items here", localizer["CollectionHeader_Empty"], StringComparison.Ordinal);

        // Outside a collection, no results is the library's own message.
        panel.SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.AllMediaKey);
        await Header.RefreshAsync();
        Assert.False(grid.ShowsEmptyCollection);
        Assert.True(grid.ShowsPlainEmpty);
    }

    [Fact]
    public async Task Parent_WithSubCollectionsIncluded_ShowsTheCheckBoxAndTheCombinedCount()
    {
        await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        var (trips, _) = await CreateParentAsync(ids);

        await Header.RefreshAsync();
        Header.SetShownCount(3);

        Assert.Equal(trips, Header.CollectionId);
        Assert.True(Header.IsParent);
        Assert.True(Header.IncludeSubCollections);
        Assert.Equal("3 items (2 + 1 in sub-collections)", Header.Subtitle);
    }

    [Fact]
    public async Task Parent_WithSubCollectionsExcluded_ShowsOnlyItsOwnCount_AndTheCheckBoxStaysUnchecked()
    {
        await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        var (trips, _) = await CreateParentAsync(ids);
        await Header.RefreshAsync();

        await Header.ApplyIncludeSubCollectionsAsync(false);
        await Header.RefreshAsync();
        Header.SetShownCount(2);

        Assert.Equal(new CollectionScope(trips), Browse.Scope);
        Assert.True(Header.IsParent);
        Assert.False(Header.IncludeSubCollections);
        Assert.Equal("2 items", Header.Subtitle);

        await Header.ApplyIncludeSubCollectionsAsync(true);
        await Header.RefreshAsync();
        Header.SetShownCount(3);

        Assert.Equal(new CollectionScope(trips, IncludeSubCollections: true), Browse.Scope);
        Assert.True(Header.IncludeSubCollections);
        Assert.Equal("3 items (2 + 1 in sub-collections)", Header.Subtitle);
    }

    [Fact]
    public async Task Parent_CountsTheMissingItemsOfItsSubCollections_OnlyWhileTheyAreIncluded()
    {
        await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        await CreateParentAsync(ids);
        var item = (await Library.Items.GetByIdsAsync([ids[2]], Token)).Single();
        item.ChangeStatus(MediaItemStatus.Missing, DateTimeOffset.UtcNow);
        await Library.Items.UpdateAsync(item, Token);

        await Header.RefreshAsync();
        Header.SetShownCount(3);
        Assert.Equal("3 items (2 + 1 in sub-collections) · 1 missing", Header.Subtitle);

        await Header.ApplyIncludeSubCollectionsAsync(false);
        await Header.RefreshAsync();
        Header.SetShownCount(2);
        Assert.Equal("2 items", Header.Subtitle);
    }

    [Fact]
    public async Task ARefreshWhileTheCheckBoxIsSaving_DoesNotPutItBack()
    {
        await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        var (trips, _) = await CreateParentAsync(ids);

        // A header of its own, whose read of the collection tree is held after it has the answer: the refresh then holds the
        // setting from before the save and applies it only after the save is done.
        var gate = new HeldTreeReadSender(Sender);
        var header = new CollectionHeaderViewModel(
            Browse,
            Results,
            gate,
            app.Services.GetRequiredService<Localizer>(),
            app.Services.GetRequiredService<CollectionManager>(),
            () => app.Services.GetRequiredService<NavigationPanelViewModel>(),
            app.Services.GetRequiredService<INotificationService>());
        await header.RefreshAsync();
        Assert.True(header.IncludeSubCollections);

        gate.HoldNextRead();
        var refresh = header.RefreshAsync();
        await gate.ReadTaken.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), Token);

        header.IncludeSubCollections = false;
        await header.ApplyIncludeSubCollectionsAsync(false);
        await TestWait.UntilAsync(() => Browse.Scope is CollectionScope { IncludeSubCollections: false }, () => $"the scope to drop sub-collections, saw {Browse.Scope}");

        Assert.Equal(new CollectionScope(trips), Browse.Scope);
        gate.Release();
        await refresh.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), Token);

        Assert.False(header.IncludeSubCollections);
    }

    [Fact]
    public async Task TickingTheCheckBox_SavesTheSettingWithTheCollection()
    {
        await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        var (trips, _) = await CreateParentAsync(ids);
        await Header.RefreshAsync();

        Header.IncludeSubCollections = false;

        await TestWait.UntilAsync(() => Browse.Scope is CollectionScope { IncludeSubCollections: false }, () => $"the scope to drop sub-collections, saw {Browse.Scope}");

        Assert.Equal(new CollectionScope(trips), Browse.Scope);
        Assert.False((await Library.Collections.GetAllAsync(Token)).Single(collection => collection.Id == trips).IncludeSubCollections);
    }

    [Fact]
    public async Task Parent_WhileASearchNarrowsTheGrid_ShowsThePlainCount()
    {
        await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        await CreateParentAsync(ids);
        await Header.RefreshAsync();

        Header.SetShownCount(1);
        Assert.Equal("1 item", Header.Subtitle);

        Header.SetShownCount(2);
        Assert.Equal("2 items", Header.Subtitle);
    }

    [Fact]
    public async Task LeafCollection_HasNoCheckBoxAndNoCombinedCount()
    {
        await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        await CreateAsync("Wedding", ids);
        await Header.RefreshAsync();
        Header.SetShownCount(3);

        Assert.False(Header.IsParent);
        Assert.Equal("3 items", Header.Subtitle);
    }

    // Trips holds two items and its sub-collection Italy a third, and Trips is left open.
    private async Task<(Id<Collection> Trips, Id<Collection> Italy)> CreateParentAsync(IReadOnlyList<Id<MediaItem>> ids)
    {
        await CreateAsync("Trips", ids.Take(2).ToList());
        var trips = (await Library.Collections.GetAllAsync(Token)).Single().Id;
        var italy = (await Sender.Send(new CreateCollectionCommand("Italy", [ids[2]], trips), Token)).CollectionId!.Value;
        await app.Services.GetRequiredService<NavigationPanelViewModel>().RefreshAsync();
        app.Services.GetRequiredService<NavigationPanelViewModel>().SelectEntry(CollectionNavigation.SectionKey, trips.ToString());
        return (trips, italy);
    }

    // Passes everything on; after the next collection tree read has its answer, it holds that read until released.
    private sealed class HeldTreeReadSender(ISender inner) : ISender
    {
        private readonly TaskCompletionSource taken = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int armed;

        public Task ReadTaken => taken.Task;

        public void HoldNextRead() => armed = 1;

        public void Release() => release.TrySetResult();

        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            var response = await inner.Send(request, cancellationToken);
            if (request is UseCases.Collections.GetCollectionTree.GetCollectionTreeQuery && Interlocked.Exchange(ref armed, 0) == 1)
            {
                taken.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }

            return response;
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest => inner.Send(request, cancellationToken);

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => inner.Send(request, cancellationToken);

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            inner.CreateStream(request, cancellationToken);

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            inner.CreateStream(request, cancellationToken);
    }

    private SearchBarViewModel SearchBar => app.Services.GetRequiredService<SearchBarViewModel>();

    private static MediaItem Item(IndexedFolder folder, string path)
    {
        var now = DateTimeOffset.UtcNow;
        var item = MediaItem.Discover(folder.Id, RelativePath.From(path), MediaType.Image, 1, now, now, null, now);
        item.ChangeStatus(MediaItemStatus.Pending, now);
        return item;
    }

    private async Task<NavigationPanelViewModel> OpenPanelAsync()
    {
        await Sender.Send(new CreateLibraryCommand("Family", app.Root), Token);
        var folder = IndexedFolder.Create(Library.Library.Id, Path.Combine(app.Root, "photos"), Path.Combine(app.Root, "photos"), DateTimeOffset.UtcNow);
        await Library.Folders.AddAsync(folder, Token);
        await Library.Items.AddRangeAsync([Item(folder, "a.jpg"), Item(folder, "b.jpg"), Item(folder, "c.jpg")], Token);
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();
        return panel;
    }

    private async Task<IReadOnlyList<Id<MediaItem>>> ItemIdsAsync() =>
        [.. (await Library.Items.GetSummariesAsync(0, 10, Token)).Select(summary => summary.Id)];

    // Creates a collection through the dialog, which selects it, and fills it.
    private async Task CreateAsync(string name, IReadOnlyList<Id<MediaItem>>? items)
    {
        dialogs.OnName = dialog => FakeCollectionDialogs.TypeAndConfirmAsync(dialog, name);
        var made = await app.Services.GetRequiredService<CollectionManager>().CreateAsync(items);
        Assert.True(made is not null, dialogs.Names[^1].Error);
    }
}
