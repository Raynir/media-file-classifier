using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Collections;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Collections.AddToCollection;
using MediaFileClassifier.UseCases.Collections.CreateCollection;
using MediaFileClassifier.UseCases.Collections.GetItemCollections;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Collections;

/// <summary>
/// The Collections section of the details panel (E11-S02-T04): chips, the "2/5" mark of a partly shared collection,
/// removing with ×, and the add flyout's rows, over a real library in a temporary folder.
/// </summary>
public sealed class DetailsCollectionsTests : IAsyncDisposable
{
    private readonly FakeCollectionDialogs dialogs = new();
    private readonly TestServices app;
    private IReadOnlyList<Id<MediaItem>> ids = [];
    private SelectionModel? selection;

    public DetailsCollectionsTests()
    {
        app = TestServices.Build(configure: services =>
        {
            services.AddSingleton<ICollectionDialogs>(dialogs);
            services.AddSingleton<IMediaResultSource>(provider => provider.GetRequiredService<LibraryItemsSource>());
        });
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IOpenLibrary Library => app.Services.GetRequiredService<ILibrarySession>().Current!;

    private ISender Sender => app.Services.GetRequiredService<ISender>();

    private Localizer Localizer => app.Services.GetRequiredService<Localizer>();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task OneItem_ShowsItsCollectionsAZ_AndNothingWhenNothingIsSelected()
    {
        var section = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        var archive = await CreateAsync("Archive");
        await CreateAsync("Unused");
        await Sender.Send(new AddToCollectionCommand(wedding, [ids[0]]), Token);
        await Sender.Send(new AddToCollectionCommand(archive, [ids[0]]), Token);

        await SelectAsync(0, 0);
        await section.RefreshAsync();

        Assert.True(section.HasItems);
        Assert.Equal(["Archive", "Wedding"], section.Chips.Select(chip => chip.Name));
        Assert.All(section.Chips, chip => Assert.False(chip.IsPartial));
        Assert.False(section.HasNoChips);

        selection!.Reset(0);
        await section.RefreshAsync();

        Assert.False(section.HasItems);
        Assert.Empty(section.Chips);
    }

    [Fact]
    public async Task ItemInNoCollection_ShowsTheEmptyHint()
    {
        var section = await StartAsync();
        await CreateAsync("Wedding");

        await SelectAsync(0, 0);
        await section.RefreshAsync();

        Assert.Empty(section.Chips);
        Assert.True(section.HasNoChips);
    }

    [Fact]
    public async Task SeveralItems_MarkAPartlySharedCollectionWithItsCount()
    {
        var section = await StartAsync();
        var shared = await CreateAsync("Shared");
        var some = await CreateAsync("Some");
        await Sender.Send(new AddToCollectionCommand(shared, ids), Token);
        await Sender.Send(new AddToCollectionCommand(some, [ids[0], ids[1]]), Token);

        await SelectAsync(0, 2);
        await section.RefreshAsync();

        var sharedChip = section.Chips.Single(chip => chip.Name == "Shared");
        var someChip = section.Chips.Single(chip => chip.Name == "Some");
        Assert.False(sharedChip.IsPartial);
        Assert.Null(sharedChip.CountText);
        Assert.True(someChip.IsPartial);
        Assert.Equal("2/3", someChip.CountText);
    }

    [Fact]
    public async Task RemoveChip_TakesTheItemOut_UpdatesTheChips_AndOffersUndo()
    {
        var section = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        await Sender.Send(new AddToCollectionCommand(wedding, [ids[0]]), Token);
        await SelectAsync(0, 0);
        await section.RefreshAsync();

        await section.Chips.Single().RemoveCommand.ExecuteAsync(null);

        Assert.Empty(section.Chips);
        Assert.Empty(await Sender.Send(new GetItemCollectionsQuery([ids[0]]), Token));
        var toast = Assert.Single(Notifications.Raised);
        Assert.Equal("Removed 1 from Wedding", toast.Message);
        Assert.NotNull(toast.Action);
    }

    [Fact]
    public async Task RemoveChip_OfAPartlySharedCollection_RemovesEveryHeldItem()
    {
        var section = await StartAsync();
        var some = await CreateAsync("Some");
        await Sender.Send(new AddToCollectionCommand(some, [ids[0], ids[1]]), Token);
        await SelectAsync(0, 2);
        await section.RefreshAsync();

        await section.Chips.Single().RemoveCommand.ExecuteAsync(null);

        Assert.Empty(section.Chips);
        Assert.Empty(await Sender.Send(new GetItemCollectionsQuery(ids), Token));
    }

    [Fact]
    public async Task Flyout_ListsEveryCollectionWithItsCheck_ToggleAddsAtOnce_AndSearchNarrowsTheRows()
    {
        var section = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        await CreateAsync("Wallpapers");
        await CreateAsync("Archive");
        await Sender.Send(new AddToCollectionCommand(wedding, [ids[0]]), Token);
        await SelectAsync(0, 1);
        await section.RefreshAsync();

        await section.LoadRowsAsync();

        Assert.Equal(["Archive", "Wallpapers", "Wedding"], section.Rows.Select(row => row.Name));
        Assert.True(section.Rows.Single(row => row.Name == "Wedding").IsSome);
        Assert.False(section.Rows.Single(row => row.Name == "Archive").IsAll);

        await section.Rows.Single(row => row.Name == "Archive").ToggleCommand.ExecuteAsync(null);

        Assert.Equal(["Archive", "Wedding"], section.Chips.Select(chip => chip.Name));
        Assert.True(section.Rows.Single(row => row.Name == "Archive").IsAll);

        section.Search = "wa";

        Assert.Equal(["Wallpapers"], section.Rows.Select(row => row.Name));
        section.Search = "zzz";
        Assert.True(section.HasNoMatch);
    }

    [Fact]
    public async Task Flyout_ToggleOfAFullyHeldCollection_RemovesTheSelection()
    {
        var section = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        await Sender.Send(new AddToCollectionCommand(wedding, [ids[0]]), Token);
        await SelectAsync(0, 0);
        await section.RefreshAsync();
        await section.LoadRowsAsync();

        await section.Rows.Single().ToggleCommand.ExecuteAsync(null);

        Assert.Empty(section.Chips);
        Assert.False(section.Rows.Single().IsAll);
    }

    [Fact]
    public async Task NewCollection_CreatesItWithTheSelection_AndShowsItsChip()
    {
        var section = await StartAsync();
        dialogs.OnName = name => FakeCollectionDialogs.TypeAndConfirmAsync(name, "Wedding");
        await SelectAsync(0, 1);
        await section.RefreshAsync();

        await section.NewCollectionCommand.ExecuteAsync(null);

        var chip = Assert.Single(section.Chips);
        Assert.Equal("Wedding", chip.Name);
        Assert.False(chip.IsPartial);
    }

    [Fact]
    public async Task ChangingTheSelection_ShowsTheNewSelectionsCollections()
    {
        var section = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        await Sender.Send(new AddToCollectionCommand(wedding, [ids[1]]), Token);
        await SelectAsync(0, 0);
        await section.RefreshAsync();
        Assert.Empty(section.Chips);

        await SelectAsync(1, 1);

        await WaitAsync(() => section.Chips.Count == 1);
        Assert.Equal("Wedding", section.Chips.Single().Name);
    }

    private FakeNotifications Notifications { get; } = new();

    private static MediaItem Item(IndexedFolder folder, string path)
    {
        var now = DateTimeOffset.UtcNow;
        var item = MediaItem.Discover(folder.Id, RelativePath.From(path), MediaType.Image, 1, now, now, null, now);
        item.ChangeStatus(MediaItemStatus.Pending, now);
        return item;
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        using var cap = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cap.CancelAfter(TimeSpan.FromSeconds(30));
        while (!condition())
        {
            await Task.Delay(10, cap.Token);
        }
    }

    private async Task SelectAsync(int first, int last)
    {
        await selection!.ApplyAsync(first, SelectionGesture.Replace);
        if (last != first)
        {
            await selection.ApplyAsync(last, SelectionGesture.Range);
        }
    }

    private async Task<DetailsCollectionsViewModel> StartAsync()
    {
        await Sender.Send(new CreateLibraryCommand("Family", app.Root), Token);
        var folder = IndexedFolder.Create(Library.Library.Id, Path.Combine(app.Root, "photos"), Path.Combine(app.Root, "photos"), DateTimeOffset.UtcNow);
        await Library.Folders.AddAsync(folder, Token);
        await Library.Items.AddRangeAsync([Item(folder, "a.jpg"), Item(folder, "b.jpg"), Item(folder, "c.jpg")], Token);
        ids = [.. (await Library.Items.GetSummariesAsync(0, 10, Token)).Select(summary => summary.Id)];
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();
        selection = new SelectionModel(() => new FakeResultSource(ids.Count))
        {
            KnownId = index => index >= 0 && index < ids.Count ? ids[index] : null,
        };
        selection.Reset(ids.Count);
        var membership = new CollectionMembership(
            Sender,
            selection,
            Notifications,
            dialogs,
            app.Services.GetRequiredService<CollectionManager>(),
            Localizer,
            () => panel);
        return new DetailsCollectionsViewModel(membership, selection, Sender, Localizer);
    }

    private async Task<Id<Domain.Collections.Collection>> CreateAsync(string name)
    {
        var result = await Sender.Send(new CreateCollectionCommand(name, null), Token);
        return result.CollectionId ?? throw new InvalidOperationException("The collection wasn't created.");
    }

    private sealed class FakeNotifications : INotificationService
    {
        public List<Notification> Raised { get; } = [];

        public void Notify(Notification notification) => Raised.Add(notification);
    }
}
