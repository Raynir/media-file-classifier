#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Collections;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Collections.AddToCollection;
using MediaFileClassifier.UseCases.Collections.CreateCollection;
using MediaFileClassifier.UseCases.Collections.DeleteParentCollection;
using MediaFileClassifier.UseCases.Collections.GetCollections;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Collections;

/// <summary>
/// Deleting a collection that has sub-collections (E11-S04-T04, D709, D710): the dialog's two choices, the toast, the items
/// that always stay, and the open view returning to All media, over a real library in a temporary folder.
/// </summary>
public sealed class DeleteParentCollectionTests : IAsyncDisposable
{
    private readonly FakeCollectionDialogs dialogs = new();
    private readonly FakeNotifications notifications = new();
    private readonly TestServices app;

    public DeleteParentCollectionTests()
    {
        app = TestServices.Build(configure: services => services.AddSingleton<ICollectionDialogs>(dialogs));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IOpenLibrary Library => app.Services.GetRequiredService<ILibrarySession>().Current!;

    private ISender Sender => app.Services.GetRequiredService<ISender>();

    private NavigationPanelViewModel Panel => app.Services.GetRequiredService<NavigationPanelViewModel>();

    private NavigationSection Section => Panel.Sections.Single(section => section.Key == CollectionNavigation.SectionKey);

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task Dialog_ForAParent_CountsDirectAndAllSubCollections_AndDefaultsToMoveUp()
    {
        var trips = await StartWithTreeAsync();
        dialogs.DeleteAnswer = false;

        var deleted = await Manager().DeleteAsync(trips, "Trips");

        Assert.False(deleted);
        var dialog = Assert.Single(dialogs.Deletes);
        Assert.True(dialog.HasSubCollections);
        Assert.Equal("It contains 2 sub-collections (3 in all, counting deeper levels). What should happen to them?", dialog.Explanation);
        Assert.True(dialog.MoveUp);
        Assert.False(dialog.DeleteSubCollections);
        Assert.Equal(4, (await ListAsync()).Count);
        Assert.Empty(notifications.Raised);
    }

    [Fact]
    public async Task Dialog_ForALeaf_IsTheSimpleOne_WithoutTheChoice()
    {
        await StartWithTreeAsync();
        var wedding = await AddAsync("Wedding");
        dialogs.DeleteAnswer = false;

        await Manager().DeleteAsync(wedding, "Wedding");

        var dialog = Assert.Single(dialogs.Deletes);
        Assert.False(dialog.HasSubCollections);
        Assert.Equal("It is empty. Only the collection goes.", dialog.Explanation);
        Assert.Equal(string.Empty, dialog.ItemsNote);
    }

    [Theory]
    [InlineData(1, 1, "It contains 1 sub-collection. What should happen to it?")]
    [InlineData(3, 3, "It contains 3 sub-collections. What should happen to them?")]
    [InlineData(3, 12, "It contains 3 sub-collections (12 in all, counting deeper levels). What should happen to them?")]
    public void Dialog_SaysOnlyOneNumber_WhenTheCountsAreEqual(int direct, int all, string expected)
    {
        var dialog = new DeleteCollectionViewModel("Trips", 5, app.Services.GetRequiredService<Ui.Localization.Localizer>(), direct, all);

        Assert.Equal(expected, dialog.Explanation);
    }

    [Fact]
    public void Choice_RadioButtons_StayInStep()
    {
        var dialog = new DeleteCollectionViewModel("Trips", 0, app.Services.GetRequiredService<Ui.Localization.Localizer>(), 2, 2);
        var changed = new List<string?>();
        dialog.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        dialog.DeleteSubCollections = true;
        Assert.False(dialog.MoveUp);
        dialog.MoveUp = true;

        Assert.False(dialog.DeleteSubCollections);
        Assert.Contains(nameof(DeleteCollectionViewModel.MoveUp), changed);
    }

    [Fact]
    public async Task MoveUp_ReparentsTheChildrenToTheGrandparent_KeepsEveryItem_AndToasts()
    {
        var trips = await StartWithTreeAsync();
        var japan = await IdAsync("Japan 2025");
        var ids = await ItemIdsAsync();
        await Sender.Send(new AddToCollectionCommand(trips, ids), Token);
        await Sender.Send(new AddToCollectionCommand(await IdAsync("Tokyo"), [ids[0]]), Token);
        dialogs.DeleteAnswer = true;

        var deleted = await Manager().DeleteAsync(trips, "Trips");

        Assert.True(deleted);
        var all = await ListAsync();
        Assert.DoesNotContain(all, collection => collection.Name == "Trips");
        Assert.Null(all.Single(collection => collection.Name == "Italy 2024").ParentId);
        Assert.Null(all.Single(collection => collection.Id == japan).ParentId);
        Assert.Equal(japan, all.Single(collection => collection.Name == "Tokyo").ParentId);
        Assert.Equal(ids.Count, (await Library.Items.GetByIdsAsync(ids, Token)).Count);
        Assert.Equal("Deleted Trips.", Assert.Single(notifications.Raised).Message);
        Assert.Equal(["Italy 2024", "Japan 2025"], Section.Entries.Select(entry => entry.Label));
    }

    [Fact]
    public async Task MoveUp_WhenANameIsTakenAtTheNewLevel_NumbersTheMovedOne_AndListsItInTheToast()
    {
        var trips = await StartWithTreeAsync();
        await AddAsync("Italy 2024");
        await Panel.RefreshAsync();
        dialogs.DeleteAnswer = true;

        await Manager().DeleteAsync(trips, "Trips");

        var all = await ListAsync();
        Assert.Contains(all, collection => collection.Name == "Italy 2024 (2)" && collection.ParentId is null);
        Assert.Equal("Deleted Trips. Renamed 1 moved collection: Italy 2024 (2)", Assert.Single(notifications.Raised).Message);
    }

    [Fact]
    public async Task DeleteBoth_RemovesEveryDescendant_ButEveryItemStaysInTheLibrary()
    {
        var trips = await StartWithTreeAsync();
        var ids = await ItemIdsAsync();
        await Sender.Send(new AddToCollectionCommand(trips, [ids[0]]), Token);
        await Sender.Send(new AddToCollectionCommand(await IdAsync("Italy 2024"), [ids[1]]), Token);
        await Sender.Send(new AddToCollectionCommand(await IdAsync("Tokyo"), ids), Token);
        var keep = await AddAsync("Wedding");
        dialogs.OnDelete = dialog => dialog.DeleteSubCollections = true;
        dialogs.DeleteAnswer = true;

        var deleted = await Manager().DeleteAsync(trips, "Trips");

        Assert.True(deleted);
        Assert.Equal([keep], (await ListAsync()).Select(collection => collection.Id));
        var after = await Library.Items.GetByIdsAsync(ids, Token);
        Assert.Equal(ids.Count, after.Count);
        Assert.All(after, item => Assert.NotEqual(MediaItemStatus.Excluded, item.Status));
        Assert.Equal("Deleted Trips and its 3 sub-collections.", Assert.Single(notifications.Raised).Message);
    }

    [Fact]
    public async Task DeleteBoth_WithOneSubCollection_UsesTheSingularToast()
    {
        await StartWithTreeAsync();
        var solo = await AddAsync("Solo");
        await AddAsync("Only child", solo);
        await Panel.RefreshAsync();
        dialogs.OnDelete = dialog => dialog.DeleteSubCollections = true;
        dialogs.DeleteAnswer = true;

        await Manager().DeleteAsync(solo, "Solo");

        Assert.Equal("Deleted Solo and its sub-collection.", Assert.Single(notifications.Raised).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delete_WhileADescendantIsOpen_FallsBackToAllMedia_OnlyWhenItWentToo(bool deleteSubCollections)
    {
        var trips = await StartWithTreeAsync();
        Panel.SelectEntry(CollectionNavigation.SectionKey, (await IdAsync("Tokyo")).ToString());
        Assert.Equal("Tokyo", Panel.SelectedEntry!.Label);
        dialogs.OnDelete = dialog => dialog.DeleteSubCollections = deleteSubCollections;
        dialogs.DeleteAnswer = true;

        await Manager().DeleteAsync(trips, "Trips");

        if (deleteSubCollections)
        {
            Assert.Equal("All media", Panel.SelectedEntry!.Label);
            Assert.Equal(BrowseScope.All, app.Services.GetRequiredService<LibraryItemsSource>().Scope);
        }
        else
        {
            // Tokyo survives the move up, so it is still the open view.
            Assert.Equal("Tokyo", Panel.SelectedEntry!.Label);
        }
    }

    [Fact]
    public async Task Delete_WhenTheParentWasDeletedElsewhere_ChangesNothingAndDoesNotToast()
    {
        var trips = await StartWithTreeAsync();
        await Sender.Send(new DeleteParentCollectionCommand(trips, SubCollectionsOnDelete.Delete), Token);
        dialogs.DeleteAnswer = true;

        var deleted = await Manager().DeleteAsync(trips, "Trips");

        Assert.False(deleted);
        Assert.Empty(notifications.Raised);
    }

    // The real notification service hands toasts to the UI thread; these tests read them from a manager of their own,
    // which reports to the fake.
    private CollectionManager Manager() => new(
        Sender,
        dialogs,
        app.Services.GetRequiredService<Ui.Localization.Localizer>(),
        () => Panel,
        notifications);

    private async Task<Id<Collection>> IdAsync(string name) => (await ListAsync()).Single(collection => collection.Name == name).Id;

    private async Task<Id<Collection>> AddAsync(string name, Id<Collection>? parent = null)
    {
        var result = await Sender.Send(new CreateCollectionCommand(name, null, parent), Token);
        return result.CollectionId ?? throw new InvalidOperationException(result.Error?.ToString());
    }

    private async Task<IReadOnlyList<CollectionSummary>> ListAsync() => await Sender.Send(new GetCollectionsQuery(), Token);

    private async Task<IReadOnlyList<Id<MediaItem>>> ItemIdsAsync() =>
        [.. (await Library.Items.GetSummariesAsync(0, 10, Token)).Select(summary => summary.Id)];

    // Trips > (Italy 2024, Japan 2025 > Tokyo), and three items in the library.
    private async Task<Id<Collection>> StartWithTreeAsync()
    {
        await Sender.Send(new CreateLibraryCommand("Family", app.Root), Token);
        var folder = IndexedFolder.Create(Library.Library.Id, Path.Combine(app.Root, "photos"), Path.Combine(app.Root, "photos"), DateTimeOffset.UtcNow);
        await Library.Folders.AddAsync(folder, Token);
        var now = DateTimeOffset.UtcNow;
        List<MediaItem> items = [];
        foreach (var path in new[] { "a.jpg", "b.jpg", "c.jpg" })
        {
            var item = MediaItem.Discover(folder.Id, RelativePath.From(path), MediaType.Image, 1, now, now, null, now);
            item.ChangeStatus(MediaItemStatus.Pending, now);
            items.Add(item);
        }

        await Library.Items.AddRangeAsync(items, Token);
        var trips = await AddAsync("Trips");
        await AddAsync("Italy 2024", trips);
        var japan = await AddAsync("Japan 2025", trips);
        await AddAsync("Tokyo", japan);
        await Panel.ActivateAsync();
        return trips;
    }

    private sealed class FakeNotifications : INotificationService
    {
        public List<Notification> Raised { get; } = [];

        public void Notify(Notification notification) => Raised.Add(notification);
    }
}
