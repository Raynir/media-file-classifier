using MediaFileClassifier.Ui.Views.Browser;
using MediaFileClassifier.Ui.ViewModels.Browser;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Controls;
using Avalonia;
#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Collections;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.Media.Images;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Collections;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Collections.GetCollectionCovers;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace MediaFileClassifier.Ui.Tests.Collections;

/// <summary>
/// The cover of a collection (E11-S03-T03, D704, D705) over a real library: the navigation entry and the header show it,
/// "Choose image file…", Reset cover, "Set as cover" and the pick of an item for it. Thumbnails of items aren't made in
/// these tests, so a custom image stands in for the picture.
/// </summary>
public sealed class CollectionCoversTests : IAsyncDisposable
{
    private readonly FakeCollectionDialogs dialogs = new();
    private readonly FakePicker picker = new();
    private readonly FakeNotifications notifications = new();
    private readonly TestServices app;
    private List<Id<MediaItem>> ids = [];

    public CollectionCoversTests()
    {
        app = TestServices.Build(configure: services =>
        {
            services.AddSingleton<ICollectionDialogs>(dialogs);
            services.AddSingleton<ICoverImagePicker>(picker);
            services.AddSingleton<ICollectionCoverStore>(new CollectionCoverStore(new ImageConverter([new TiffImageDecoder()]), NullLogger<CollectionCoverStore>.Instance));
            services.AddSingleton<IAiProviderRegistry>(new AiProviderRegistry([], TimeProvider.System));
            services.AddSingleton<IMediaResultSource>(provider => provider.GetRequiredService<LibraryItemsSource>());
        });

        // AddUi registers INotificationService after configure runs, so a fake registered there is never used by the
        // container's services (MFC-1141); record what the real service raises too. It raises at once on the UI thread.
        app.Services.GetRequiredService<NotificationService>().Raised += (_, notification) => notifications.Notify(notification);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IOpenLibrary Library => app.Services.GetRequiredService<ILibrarySession>().Current!;

    private ISender Sender => app.Services.GetRequiredService<ISender>();

    private CollectionCovers Covers => app.Services.GetRequiredService<CollectionCovers>();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public Task ChoosingAnImage_ShowsItInTheNavigationEntry_AndTheHeader() => TestApp.RunAsync(async () =>
    {
            var panel = await OpenPanelAsync();
            var id = await CreateAsync("Wedding");
            var entry = EntryOf(panel, id);
            Assert.Null(entry.CoverImage);
            picker.Path = WritePicture("cover.png", 400, 300);

            await Covers.ChooseImageAsync(id);
            await panel.RefreshAsync();

            Assert.NotNull(entry.CoverImage);
            var header = app.Services.GetRequiredService<CollectionHeaderViewModel>();
            await header.RefreshAsync();
            Assert.NotNull(header.CoverImage);
            Assert.Single(Directory.GetFiles(Library.Layout.CoversDirectory));
    });

    [Fact]
    public Task ChoosingAnImage_ThatCannotBeUsed_SaysWhy_AndKeepsTheCover() => TestApp.RunAsync(async () =>
    {
            var panel = await OpenPanelAsync();
            var id = await CreateAsync("Wedding");
            picker.Path = WritePicture("cover.png", 100, 100);
            await Covers.ChooseImageAsync(id);
            await panel.RefreshAsync();
            var before = EntryOf(panel, id).CoverKey;
            var notes = Path.Combine(app.Root, "notes.png");
            await File.WriteAllTextAsync(notes, "not a picture", Token);
            picker.Path = notes;

            await Covers.ChooseImageAsync(id);
            await panel.RefreshAsync();

            var message = Assert.Single(notifications.Raised);
            Assert.Equal("Couldn't use that image. It isn't a picture the app can open.", message.Message);
            Assert.Equal(NotificationSeverity.Warning, message.Severity);
            Assert.Equal(before, EntryOf(panel, id).CoverKey);
    });

    [Fact]
    public Task ChoosingAnImage_CancellingThePicker_ChangesNothing() => TestApp.RunAsync(async () =>
    {
        // On the UI thread, so a notification would reach the recorder at once (MFC-1141).
        await OpenPanelAsync();
        var id = await CreateAsync("Wedding");
        picker.Path = null;

        await Covers.ChooseImageAsync(id);

        Assert.Empty(notifications.Raised);
        Assert.Empty(await Sender.Send(new GetCollectionCoversQuery(), Token));
    });

    [Fact]
    public Task Reset_ReturnsTheEntryToItsIcon_AndDeletesTheCopy() => TestApp.RunAsync(async () =>
    {
            var panel = await OpenPanelAsync();
            var id = await CreateAsync("Wedding");
            picker.Path = WritePicture("cover.png", 400, 300);
            await Covers.ChooseImageAsync(id);
            await panel.RefreshAsync();
            Assert.NotNull(EntryOf(panel, id).CoverImage);

            await Covers.ResetAsync(id);
            await panel.RefreshAsync();

            Assert.Null(EntryOf(panel, id).CoverImage);
            Assert.Empty(Directory.GetFiles(Library.Layout.CoversDirectory));
    });

    [Fact]
    public async Task EntryContextMenu_OffersTheCoverChoices_InTheDesignOrder()
    {
        var panel = await OpenPanelAsync();
        var id = await CreateAsync("Wedding");

        var labels = EntryOf(panel, id).Actions.Select(action => action.Label).ToList();

        Assert.Equal(
            ["Open", "New sub-collection…", "Move to…", "Use an item from this collection…", "Choose image file…", "Reset cover", "Rename…", "Delete…"],
            labels);
    }

    [Fact]
    public async Task SetAsCover_NeedsExactlyOneItemInAnOpenCollection_AndPinsIt()
    {
        var panel = await OpenPanelAsync();
        var id = await CreateAsync("Wedding", ids);
        var (covers, selection) = ManualCovers(panel);
        Assert.False(covers.CanSetSelectionAsCover);

        await selection.ApplyAsync(0, SelectionGesture.Replace);
        await selection.ApplyAsync(1, SelectionGesture.Range);
        Assert.False(covers.CanSetSelectionAsCover);

        await selection.ApplyAsync(1, SelectionGesture.Replace);
        Assert.True(covers.CanSetSelectionAsCover);
        await covers.SetSelectionAsCoverAsync();

        var cover = (await Sender.Send(new GetCollectionCoversQuery(), Token))[id];
        Assert.Equal((ids[1], true), (cover.ItemId, cover.IsPinned));

        panel.SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.AllMediaKey);
        Assert.False(covers.CanSetSelectionAsCover);
    }

    [Fact]
    public async Task PickingAnItem_TheNextItemClickedBecomesTheCover_AndThePickEnds()
    {
        var panel = await OpenPanelAsync();
        var id = await CreateAsync("Wedding", ids);
        var (covers, selection) = ManualCovers(panel);
        await selection.ApplyAsync(0, SelectionGesture.Replace);

        covers.StartPick(id);

        Assert.True(covers.IsPicking);
        Assert.Equal(0, selection.Count);
        await selection.ApplyAsync(2, SelectionGesture.Replace);
        await TestWait.UntilAsync(async _ => (await Sender.Send(new GetCollectionCoversQuery(), Token))[id].IsPinned, held => held, _ => "the cover to be pinned");
        Assert.False(covers.IsPicking);
        Assert.Equal(ids[2], (await Sender.Send(new GetCollectionCoversQuery(), Token))[id].ItemId);
    }

    [Fact]
    public Task PickingAnItem_ADragFromEmptySpaceDrawsNoRectangle() => TestApp.RunAsync(async () =>
    {
        await OpenPanelAsync();
        var id = await CreateAsync("Wedding", ids);
        var header = app.Services.GetRequiredService<CollectionHeaderViewModel>();
        await header.RefreshAsync();
        app.Services.GetRequiredService<CollectionCovers>().StartPick(id);
        Assert.True(header.IsPicking);
        var source = new FakeResultSource(3);
        var loader = new ThumbnailLoader(new FakeBrowserSession(), new FakeThumbnailCache(), new ThumbnailBitmapCache());
        var grid = new ThumbnailGridViewModel(source, loader, new FakeItemOpener(), new FakeJobSystem(), new FakeTileSizeSender(), new SelectionModel(() => source), header: header);
        await grid.ActivateAsync();
        var view = new ThumbnailGridView { DataContext = grid };
        var window = new Window { Width = 1200, Height = 800, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var scroller = view.FindControl<ScrollViewer>("Scroller")!;
        Point At(double x, double y) => scroller.TranslatePoint(new Point(x, y), window)!.Value;

        window.MouseDown(At(600, 500), MouseButton.Left);
        window.MouseMove(At(100, 20), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.False(grid.IsRubberBandSelecting);
        window.MouseUp(At(100, 20), MouseButton.Left);
        window.Close();
        grid.Deactivate();
    });

    [Fact]
    public async Task PickingAnItem_CancelledOrLeft_ChangesNothing()
    {
        var panel = await OpenPanelAsync();
        var id = await CreateAsync("Wedding", ids);
        var (covers, selection) = ManualCovers(panel);

        covers.StartPick(id);
        covers.CancelPick();
        await selection.ApplyAsync(1, SelectionGesture.Replace);
        Assert.False((await Sender.Send(new GetCollectionCoversQuery(), Token))[id].IsPinned);

        // Going to another entry ends the pick, so the next click there isn't taken for the cover.
        await selection.ApplyAsync(1, SelectionGesture.Toggle);
        covers.StartPick(id);
        panel.SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.AllMediaKey);
        await selection.ApplyAsync(2, SelectionGesture.Replace);

        Assert.False(covers.IsPicking);
        Assert.False((await Sender.Send(new GetCollectionCoversQuery(), Token))[id].IsPinned);
    }

    [Fact]
    public async Task StartPick_ForACollectionThatIsNotOpen_DoesNothing()
    {
        var panel = await OpenPanelAsync();
        await CreateAsync("Wedding", ids);
        var other = await CreateAsync("Trip");
        panel.SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.AllMediaKey);
        var (covers, _) = ManualCovers(panel);

        covers.StartPick(other);

        Assert.False(covers.IsPicking);
    }

    private static NavigationEntry EntryOf(NavigationPanelViewModel panel, Id<Collection> id) =>
        panel.Sections.SelectMany(section => section.Entries).Single(entry => entry.Key == id.ToString());

    private static MediaItem Item(IndexedFolder folder, string path)
    {
        var now = DateTimeOffset.UtcNow;
        var item = MediaItem.Discover(folder.Id, RelativePath.From(path), MediaType.Image, 1, now, now, null, now);
        item.ChangeStatus(MediaItemStatus.Pending, now);
        return item;
    }

    // A second CollectionCovers over a selection the test controls, as the membership tests have it.
    private (CollectionCovers Covers, SelectionModel Selection) ManualCovers(NavigationPanelViewModel panel)
    {
        var selection = new SelectionModel(() => new FakeResultSource(ids.Count))
        {
            KnownId = index => index >= 0 && index < ids.Count ? ids[index] : null,
        };
        selection.Reset(ids.Count);
        var membership = new Ui.Collections.CollectionMembership(
            Sender,
            selection,
            notifications,
            dialogs,
            app.Services.GetRequiredService<CollectionManager>(),
            app.Services.GetRequiredService<Localizer>(),
            () => panel);
        var covers = new CollectionCovers(
            Sender,
            app.Services.GetRequiredService<ILibrarySession>(),
            app.Services.GetRequiredService<ThumbnailLoader>(),
            app.Services.GetRequiredService<ThumbnailBitmapCache>(),
            app.Services.GetRequiredService<ICollectionCoverStore>(),
            picker,
            notifications,
            app.Services.GetRequiredService<Localizer>(),
            selection,
            membership);
        return (covers, selection);
    }

    private async Task<NavigationPanelViewModel> OpenPanelAsync()
    {
        await Sender.Send(new CreateLibraryCommand("Family", app.Root), Token);
        var folder = IndexedFolder.Create(Library.Library.Id, Path.Combine(app.Root, "photos"), Path.Combine(app.Root, "photos"), DateTimeOffset.UtcNow);
        await Library.Folders.AddAsync(folder, Token);
        await Library.Items.AddRangeAsync([Item(folder, "a.jpg"), Item(folder, "b.jpg"), Item(folder, "c.jpg")], Token);
        ids = [.. (await Library.Items.GetSummariesAsync(0, 10, Token)).Select(summary => summary.Id)];
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();
        return panel;
    }

    // Creates a collection through the dialog, which selects it, and fills it.
    private async Task<Id<Collection>> CreateAsync(string name, IReadOnlyList<Id<MediaItem>>? items = null)
    {
        dialogs.OnName = dialog => FakeCollectionDialogs.TypeAndConfirmAsync(dialog, name);
        var made = await app.Services.GetRequiredService<CollectionManager>().CreateAsync(items);
        return made?.CollectionId ?? throw new InvalidOperationException("The collection wasn't created.");
    }

    private string WritePicture(string name, int width, int height)
    {
        var path = Path.Combine(app.Root, name);
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Teal);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private sealed class FakePicker : ICoverImagePicker
    {
        public string? Path { get; set; }

        public Task<string?> PickAsync() => Task.FromResult(Path);
    }

    private sealed class FakeNotifications : INotificationService
    {
        public List<Notification> Raised { get; } = [];

        public void Notify(Notification notification) => Raised.Add(notification);
    }
}
