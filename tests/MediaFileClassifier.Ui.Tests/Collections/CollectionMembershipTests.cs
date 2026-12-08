using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Browsing.Selection;
using MediaFileClassifier.UseCases.Collections.AddToCollection;
using MediaFileClassifier.UseCases.Collections.CreateCollection;
using MediaFileClassifier.UseCases.Collections.GetItemCollections;
using MediaFileClassifier.UseCases.Collections.RemoveFromCollection;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Collections;

/// <summary>
/// Adding items to collections and removing them (E11-S02-T03): the toasts with Undo, the submenu, the picker and a drop,
/// over a real library in a temporary folder.
/// </summary>
public sealed class CollectionMembershipTests : IAsyncDisposable
{
    private readonly FakeCollectionDialogs dialogs = new();
    private readonly FakeNotifications notifications = new();
    private readonly TestServices app;
    private NavigationPanelViewModel? panel;
    private IReadOnlyList<Id<MediaItem>> ids = [];

    public CollectionMembershipTests()
    {
        // The plain library results answer "which of these items exist", which resolving a selection asks.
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
    public async Task Add_PutsTheItemsIn_SaysHowManyWereThereAlready_AndUndoRemovesOnlyWhatWasAdded()
    {
        var membership = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        await Sender.Send(new AddToCollectionCommand(wedding, [ids[0]]), Token);

        await membership.AddAsync(wedding, "Wedding", ids);

        Assert.Equal(ids.Count, (await MembersAsync(wedding)).Count);
        var toast = notifications.Raised.Single();
        Assert.Equal("Added 2 to Wedding (1 were already in it)", toast.Message);
        Assert.Equal("Undo", toast.Action?.Label);
        Assert.Equal(CollectionMembership.UndoCommandId, toast.Action?.CommandId);

        await membership.UndoLastAsync();

        Assert.Equal([ids[0]], await MembersAsync(wedding));
        Assert.False(membership.CanUndo);
    }

    [Fact]
    public async Task Add_OfItemsAlreadyIn_SaysSoAndOffersNoUndo()
    {
        var membership = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        await Sender.Send(new AddToCollectionCommand(wedding, ids), Token);

        await membership.AddAsync(wedding, "Wedding", ids);

        var toast = notifications.Raised.Single();
        Assert.Equal("Everything was already in Wedding", toast.Message);
        Assert.Null(toast.Action);
        Assert.False(membership.CanUndo);
    }

    [Fact]
    public async Task Remove_TakesTheItemsOut_AndUndoPutsThemBack()
    {
        var membership = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        await Sender.Send(new AddToCollectionCommand(wedding, ids), Token);

        await membership.RemoveAsync(wedding, "Wedding", [ids[0], ids[1]]);

        Assert.Equal([ids[2]], await MembersAsync(wedding));
        Assert.Equal("Removed 2 from Wedding", notifications.Raised.Single().Message);

        await membership.UndoLastAsync();

        Assert.Equal(ids.Count, (await MembersAsync(wedding)).Count);
    }

    [Fact]
    public async Task Toggle_RemovesFromAFullyCheckedCollection_AndAddsToAPartlyCheckedOne()
    {
        var membership = await StartAsync();
        var full = await CreateAsync("Full");
        var some = await CreateAsync("Some");
        await Sender.Send(new AddToCollectionCommand(full, ids), Token);
        await Sender.Send(new AddToCollectionCommand(some, [ids[0]]), Token);
        var (choices, _) = await membership.RecentChoicesAsync(ids, Token);

        var fullChoice = choices.Single(choice => choice.Collection.Name == "Full");
        var someChoice = choices.Single(choice => choice.Collection.Name == "Some");
        Assert.Equal(MembershipState.All, fullChoice.State);
        Assert.Equal(MembershipState.Some, someChoice.State);
        await membership.ToggleAsync(fullChoice, ids);
        await membership.ToggleAsync(someChoice, ids);

        Assert.Empty(await MembersAsync(full));
        Assert.Equal(ids.Count, (await MembersAsync(some)).Count);
    }

    [Fact]
    public async Task RecentChoices_ListsAtMostEight_WithTheTotal_AndTheLatestUsedFirst()
    {
        var membership = await StartAsync();
        var first = await CreateAsync("C1");
        for (var number = 2; number <= 9; number++)
        {
            await CreateAsync($"C{number}");
        }

        await Sender.Send(new AddToCollectionCommand(first, [ids[0]]), Token);

        var (recent, total) = await membership.RecentChoicesAsync(ids, Token);

        Assert.Equal(9, total);
        Assert.Equal(CollectionMembership.RecentCount, recent.Count);
        Assert.Equal("C1", recent[0].Collection.Name);
        Assert.Equal(MembershipState.Some, recent[0].State);
        Assert.All(recent.Skip(1), choice => Assert.Equal(MembershipState.None, choice.State));
    }

    [Fact]
    public async Task Pick_AppliesEveryTickAndUntickAtOnce_WithOneToast_AndUndoReversesBoth()
    {
        var membership = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        var archive = await CreateAsync("Archive");
        await Sender.Send(new AddToCollectionCommand(archive, ids), Token);
        dialogs.OnPicker = picker =>
        {
            picker.Rows.Single(row => row.Name == "Wedding").Toggle();
            picker.Rows.Single(row => row.Name == "Archive").Toggle();
            picker.OkCommand.Execute(null);
        };

        await membership.PickAsync(ids);

        Assert.Equal(ids.Count, (await MembersAsync(wedding)).Count);
        Assert.Empty(await MembersAsync(archive));
        Assert.Equal("Updated 2 collections", notifications.Raised.Single().Message);

        await membership.UndoLastAsync();

        Assert.Empty(await MembersAsync(wedding));
        Assert.Equal(ids.Count, (await MembersAsync(archive)).Count);
    }

    [Fact]
    public async Task Pick_CancelledOrUnchanged_ChangesNothingAndSaysNothing()
    {
        var membership = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        dialogs.OnPicker = picker =>
        {
            picker.Rows.Single().Toggle();
            picker.CancelCommand.Execute(null);
        };

        await membership.PickAsync(ids);

        Assert.Empty(await MembersAsync(wedding));
        Assert.Empty(notifications.Raised);
    }

    [Fact]
    public async Task Picker_Search_NarrowsTheRows_AndSomeRowsTickThenUntick()
    {
        var membership = await StartAsync();
        await CreateAsync("Wedding");
        await CreateAsync("Wallpapers");
        var some = await CreateAsync("Holiday");
        await Sender.Send(new AddToCollectionCommand(some, [ids[0]]), Token);
        dialogs.OnPicker = picker =>
        {
            picker.Search = "wa";
            Assert.Equal(["Wallpapers"], picker.Rows.Select(row => row.Name));
            picker.Search = "zzz";
            Assert.True(picker.HasNoMatch);
            picker.Search = string.Empty;
            Assert.Equal(3, picker.Rows.Count);
            var holiday = picker.Rows.Single(row => row.Name == "Holiday");
            Assert.True(holiday.IsSome);
            holiday.Toggle();
            Assert.True(holiday.IsAll);
            holiday.Toggle();
            Assert.False(holiday.IsAll);
            Assert.False(holiday.IsSome);
            picker.CancelCommand.Execute(null);
        };

        await membership.PickAsync(ids);

        Assert.Single(dialogs.Pickers);
    }

    [Fact]
    public async Task Drop_AddsTheDraggedItems_NeverMovesThem_AndTheHintCountsThem()
    {
        var membership = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        var other = await CreateAsync("Other");
        await Sender.Send(new AddToCollectionCommand(other, ids), Token);
        var payload = new ItemDragPayload(ItemSelection.Of([ids[0], ids[1]]), 2);

        await membership.DropAsync(wedding, "Wedding", payload);

        Assert.True((await MembersAsync(wedding)).ToHashSet().SetEquals([ids[0], ids[1]]));
        Assert.Equal(ids.Count, (await MembersAsync(other)).Count);
        Assert.Equal("Added 2 to Wedding", notifications.Raised.Single().Message);
        Assert.Equal("Add 2 to Wedding", membership.DropHint("Wedding", payload));
        Assert.Equal("Add to Wedding", membership.DropHint("Wedding", payload with { Count = 1 }));
    }

    [Fact]
    public async Task CollectionEntries_TakeDroppedItems_AndHintWhatTheDropDoes()
    {
        await StartAsync();
        var wedding = await CreateAsync("Wedding");
        await panel!.RefreshAsync();
        var entry = panel.Sections.Single(section => section.Key == CollectionNavigation.SectionKey).Entries.Single();
        var payload = new ItemDragPayload(ItemSelection.Of(ids), ids.Count);

        Assert.Equal("Add 3 to Wedding", entry.DropHint!(payload));
        await entry.DropItems!(payload);

        Assert.Equal(ids.Count, (await MembersAsync(wedding)).Count);
        Assert.Null(panel.Sections.First(section => section.Key != CollectionNavigation.SectionKey).Entries.First().DropItems);
        entry.ActiveDropHint = "Add 3 to Wedding";
        Assert.True(entry.IsDropTarget);
        Assert.Equal("Add 3 to Wedding", entry.TrailingText);
        entry.ActiveDropHint = null;
        Assert.False(entry.IsDropTarget);
        Assert.Equal(entry.CountText, entry.TrailingText);
    }

    [Fact]
    public async Task AddToNew_CreatesTheCollectionWithTheItems_AndSaysSo()
    {
        var membership = await StartAsync();
        dialogs.OnName = name => FakeCollectionDialogs.TypeAndConfirmAsync(name, "Wedding");

        await membership.AddToNewAsync(ids);

        Assert.Equal("Created Wedding · added 3 items", notifications.Raised.Single().Message);
        var summary = Assert.Single(await Sender.Send(new UseCases.Collections.GetCollections.GetCollectionsQuery(), Token));
        Assert.Equal(ids.Count, summary.ItemCount);
    }

    [Fact]
    public async Task AddToNew_WhenCancelled_CreatesNothing()
    {
        var membership = await StartAsync();

        await membership.AddToNewAsync(ids);

        Assert.Empty(await Sender.Send(new UseCases.Collections.GetCollections.GetCollectionsQuery(), Token));
        Assert.Empty(notifications.Raised);
    }

    [Fact]
    public async Task AddToCollectionSubmenu_ListsTheRecentCollectionsWithTheirChecks_AndNewCollection()
    {
        var membership = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        var some = await CreateAsync("Some_One");
        await Sender.Send(new AddToCollectionCommand(wedding, ids), Token);
        await Sender.Send(new AddToCollectionCommand(some, [ids[0]]), Token);
        var (registry, selection) = Commands(membership);
        await SelectAllAsync(selection);

        var submenu = await LoadSubmenuAsync(registry);

        var rows = submenu.Items.OfType<MenuAction>().ToList();
        Assert.Equal(["New collection…", "Some_One", "Wedding"], rows.Select(row => row.PlainLabel).Order(StringComparer.Ordinal));
        Assert.Equal("Some__One", rows.Single(row => row.PlainLabel == "Some_One").Label);
        Assert.DoesNotContain(rows, row => row.PlainLabel == "More collections…");
        Assert.Single(submenu.Items.OfType<MenuSeparator>());
    }

    [Fact]
    public async Task AddToCollectionSubmenu_OfferMoreCollectionsOnlyBeyondEight()
    {
        var membership = await StartAsync();
        for (var number = 1; number <= 9; number++)
        {
            await CreateAsync($"C{number}");
        }

        var (registry, selection) = Commands(membership);
        await SelectAllAsync(selection);

        var submenu = await LoadSubmenuAsync(registry);

        var labels = submenu.Items.OfType<MenuAction>().Select(row => row.PlainLabel).ToList();
        Assert.Equal(8 + 2, labels.Count);
        Assert.Contains("More collections…", labels);
        Assert.Equal("New collection…", labels[^1]);
    }

    [Fact]
    public async Task AddToCollectionSubmenu_WithNoCollections_HasOnlyNewCollection()
    {
        var membership = await StartAsync();
        var (registry, selection) = Commands(membership);
        await SelectAllAsync(selection);

        var submenu = await LoadSubmenuAsync(registry);

        Assert.Equal(["New collection…"], submenu.Items.OfType<MenuAction>().Select(row => row.PlainLabel));
        Assert.Empty(submenu.Items.OfType<MenuSeparator>());
    }

    [Fact]
    public async Task AddToCollection_AppliesOnlyToASelection_AndRemoveFromOnlyInsideACollection_WithItsName()
    {
        var membership = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        var (registry, selection) = Commands(membership);
        var menu = new BrowserContextMenu(registry, Localizer);

        Assert.Empty(menu.Build());

        await SelectAllAsync(selection);
        await Sender.Send(new AddToCollectionCommand(wedding, ids), Token);
        var closed = menu.Build().Select(entry => entry.PlainLabel).ToList();
        Assert.Contains("Add to collection", closed);
        Assert.DoesNotContain(closed, label => label.StartsWith("Remove from", StringComparison.Ordinal));

        await panel!.RefreshAsync();
        panel.Select(panel.Sections.Single(section => section.Key == CollectionNavigation.SectionKey).Entries.Single());
        var open = menu.Build().Select(entry => entry.PlainLabel).ToList();
        Assert.Contains("Remove from Wedding", open);
        Assert.True(open.IndexOf("Add to collection") < open.IndexOf("Remove from Wedding"));

        await registry[CollectionItemCommands.RemoveFrom].ExecuteAsync();

        Assert.Empty(await MembersAsync(wedding));
        Assert.Equal("Removed 3 from Wedding", notifications.Raised.Single().Message);
    }

    [Fact]
    public async Task RemoveFrom_InAParentThatShowsItsSubCollections_NamesTheSubCollectionHoldingTheItems_AndRemovesFromIt()
    {
        var membership = await StartAsync();
        var trips = await CreateAsync("Trips");
        var italy = (await Sender.Send(new CreateCollectionCommand("Italy", null, trips), Token)).CollectionId!.Value;
        var (registry, selection) = Commands(membership);
        var menu = new BrowserContextMenu(registry, Localizer);
        await Sender.Send(new AddToCollectionCommand(italy, ids), Token);
        await panel!.RefreshAsync();
        panel.Select(panel.FindCollection(trips)!);
        await SelectAllAsync(selection);
        await membership.WatchRemoveTargetAsync();

        Assert.Contains("Remove from Italy", menu.Build().Select(entry => entry.PlainLabel));

        await registry[CollectionItemCommands.RemoveFrom].ExecuteAsync();

        Assert.Empty(await MembersAsync(italy));
        Assert.Equal("Removed 3 from Italy", notifications.Raised.Single().Message);

        await membership.UndoLastAsync();

        Assert.Equal(ids.Count, (await MembersAsync(italy)).Count);
    }

    [Fact]
    public async Task RemoveFrom_WhenTheItemsAreInTheParentAndASubCollection_RemovesFromBoth_AndUndoPutsThemBack()
    {
        var membership = await StartAsync();
        var trips = await CreateAsync("Trips");
        var italy = (await Sender.Send(new CreateCollectionCommand("Italy", null, trips), Token)).CollectionId!.Value;
        var (registry, selection) = Commands(membership);
        var menu = new BrowserContextMenu(registry, Localizer);
        await Sender.Send(new AddToCollectionCommand(trips, [ids[0]]), Token);
        await Sender.Send(new AddToCollectionCommand(italy, [ids[1], ids[2]]), Token);
        await panel!.RefreshAsync();
        panel.Select(panel.FindCollection(trips)!);
        await SelectAllAsync(selection);
        await membership.WatchRemoveTargetAsync();

        Assert.Contains("Remove from Trips and sub-collections", menu.Build().Select(entry => entry.PlainLabel));

        await registry[CollectionItemCommands.RemoveFrom].ExecuteAsync();

        Assert.Empty(await MembersAsync(trips));
        Assert.Empty(await MembersAsync(italy));
        Assert.Equal("Removed 3 from 2 collections", notifications.Raised.Single().Message);

        await membership.UndoLastAsync();

        Assert.Equal([ids[0]], await MembersAsync(trips));
        Assert.Equal(2, (await MembersAsync(italy)).Count);
    }

    [Fact]
    public async Task RemoveFrom_InAParentThatLeavesItsSubCollectionsOut_StaysWithTheParent()
    {
        var membership = await StartAsync();
        var trips = await CreateAsync("Trips");
        var italy = (await Sender.Send(new CreateCollectionCommand("Italy", null, trips), Token)).CollectionId!.Value;
        var (registry, selection) = Commands(membership);
        var menu = new BrowserContextMenu(registry, Localizer);
        await Sender.Send(new AddToCollectionCommand(italy, ids), Token);
        await Sender.Send(new AddToCollectionCommand(trips, [ids[0]]), Token);
        await app.Services.GetRequiredService<CollectionManager>().SetIncludeSubCollectionsAsync(trips, include: false);
        panel!.Select(panel.FindCollection(trips)!);
        await SelectAllAsync(selection);
        await membership.WatchRemoveTargetAsync();

        Assert.Contains("Remove from Trips", menu.Build().Select(entry => entry.PlainLabel));

        await registry[CollectionItemCommands.RemoveFrom].ExecuteAsync();

        Assert.Empty(await MembersAsync(trips));
        Assert.Equal(ids.Count, (await MembersAsync(italy)).Count);
    }

    [Fact]
    public async Task RemoveFromLabel_FollowsTheIncludeSetting_WithoutANewSelection()
    {
        var membership = await StartAsync();
        var trips = await CreateAsync("Trips");
        var italy = (await Sender.Send(new CreateCollectionCommand("Italy", null, trips), Token)).CollectionId!.Value;
        var (registry, selection) = Commands(membership);
        var menu = new BrowserContextMenu(registry, Localizer);
        await Sender.Send(new AddToCollectionCommand(italy, ids), Token);
        await panel!.RefreshAsync();
        panel.Select(panel.FindCollection(trips)!);
        await SelectAllAsync(selection);
        await membership.WatchRemoveTargetAsync();
        Assert.Contains("Remove from Italy", menu.Build().Select(entry => entry.PlainLabel));

        await app.Services.GetRequiredService<CollectionManager>().SetIncludeSubCollectionsAsync(trips, include: false);

        Assert.Contains("Remove from Trips", menu.Build().Select(entry => entry.PlainLabel));
    }

    [Fact]
    public async Task RemoveFrom_WhenALaterCollectionFails_TellsWhatWasRemoved_AndUndoPutsItBack()
    {
        await StartAsync();
        var trips = await CreateAsync("Trips");
        var italy = (await Sender.Send(new CreateCollectionCommand("Italy", null, trips), Token)).CollectionId!.Value;
        await Sender.Send(new AddToCollectionCommand(trips, [ids[0]]), Token);
        await Sender.Send(new AddToCollectionCommand(italy, [ids[1], ids[2]]), Token);
        await panel!.RefreshAsync();
        panel.Select(panel.FindCollection(trips)!);

        // Holders go in name order, so Italy is emptied first and then the removal from Trips fails.
        var failing = new FailingSender(Sender, failOnRemoveNumber: 2);
        var membership = new CollectionMembership(
            failing,
            selection!,
            notifications,
            dialogs,
            app.Services.GetRequiredService<CollectionManager>(),
            Localizer,
            () => panel);
        await SelectAllAsync(selection!);

        await membership.RemoveSelectedFromOpenAsync();

        Assert.Empty(await MembersAsync(italy));
        Assert.Equal([ids[0]], await MembersAsync(trips));
        var toast = notifications.Raised.Single();
        Assert.Equal("Couldn't remove the items from every collection", toast.Message);
        Assert.Equal("Undo", toast.Action?.Label);

        await membership.UndoLastAsync();

        Assert.Equal(2, (await MembersAsync(italy)).Count);
    }

    [Fact]
    public async Task UndoCommand_AppliesOnlyWhileAChangeCanBeUndone_AndRunsIt()
    {
        var membership = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        var (registry, _) = Commands(membership);
        var undo = registry[CollectionMembership.UndoCommandId];
        Assert.False(undo.IsApplicable);

        await membership.AddAsync(wedding, "Wedding", ids);
        Assert.True(undo.IsApplicable);
        await undo.ExecuteAsync();

        Assert.Empty(await MembersAsync(wedding));
        Assert.False(undo.IsApplicable);
    }

    [Fact]
    public async Task Undo_AfterTheCollectionWasDeleted_DoesNotThrow_AndIsUsedUp()
    {
        var membership = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        await membership.AddAsync(wedding, "Wedding", ids);
        await Sender.Send(new UseCases.Collections.DeleteCollection.DeleteCollectionCommand(wedding), Token);

        await membership.UndoLastAsync();

        Assert.False(membership.CanUndo);
    }

    [Fact]
    public async Task Pick_WhenACollectionVanishedMeanwhile_KeepsWhatWasApplied_WithUndoAndAWarning()
    {
        var membership = await StartAsync();
        var first = await CreateAsync("A first");
        var second = await CreateAsync("B second");
        dialogs.OnPicker = picker =>
        {
            picker.Rows.Single(row => row.Name == "A first").Toggle();
            picker.Rows.Single(row => row.Name == "B second").Toggle();
            picker.OkCommand.Execute(null);

            // The second collection is deleted between the dialog and the changes.
            Sender.Send(new UseCases.Collections.DeleteCollection.DeleteCollectionCommand(second), Token).GetAwaiter().GetResult();
        };

        await membership.PickAsync(ids);

        // Whether the use case fails or skips a gone collection, nothing may escape and the first change keeps its Undo.
        Assert.Equal(ids.Count, (await MembersAsync(first)).Count);
        Assert.True(membership.CanUndo);
        await membership.UndoLastAsync();
        Assert.Empty(await MembersAsync(first));
    }

    [Fact]
    public async Task AddToNew_DropsTheUndoOfTheEarlierChange_SinceItsToastIsReplaced()
    {
        var membership = await StartAsync();
        var wedding = await CreateAsync("Wedding");
        await membership.AddAsync(wedding, "Wedding", [ids[0]]);
        Assert.True(membership.CanUndo);
        dialogs.OnName = name => FakeCollectionDialogs.TypeAndConfirmAsync(name, "Archive");

        await membership.AddToNewAsync(ids);

        Assert.False(membership.CanUndo);
    }

    private static MediaItem Item(IndexedFolder folder, string path)
    {
        var now = DateTimeOffset.UtcNow;
        var item = MediaItem.Discover(folder.Id, RelativePath.From(path), MediaType.Image, 1, now, now, null, now);
        item.ChangeStatus(MediaItemStatus.Pending, now);
        return item;
    }

    private static async Task SelectAllAsync(SelectionModel selection)
    {
        await selection.ApplyAsync(0, SelectionGesture.Replace);
        await selection.ApplyAsync(2, SelectionGesture.Range);
    }

    private async Task<DynamicSubmenu> LoadSubmenuAsync(CommandRegistry registry)
    {
        // Building the context menu refreshes the commands, which loads the submenu.
        var submenu = new BrowserContextMenu(registry, Localizer.Current).Build().OfType<DynamicSubmenu>().Single();
        await WaitAsync(() => submenu.Items.Count > 0);
        return submenu;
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

    private async Task<CollectionMembership> StartAsync()
    {
        await Sender.Send(new CreateLibraryCommand("Family", app.Root), Token);
        var folder = IndexedFolder.Create(Library.Library.Id, Path.Combine(app.Root, "photos"), Path.Combine(app.Root, "photos"), DateTimeOffset.UtcNow);
        await Library.Folders.AddAsync(folder, Token);
        await Library.Items.AddRangeAsync([Item(folder, "a.jpg"), Item(folder, "b.jpg"), Item(folder, "c.jpg")], Token);
        ids = [.. (await Library.Items.GetSummariesAsync(0, 10, Token)).Select(summary => summary.Id)];
        panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();
        selection = new SelectionModel(() => new FakeResultSource(ids.Count))
        {
            KnownId = index => index >= 0 && index < ids.Count ? ids[index] : null,
        };
        selection.Reset(ids.Count);
        return new CollectionMembership(
            Sender,
            selection,
            notifications,
            dialogs,
            app.Services.GetRequiredService<CollectionManager>(),
            Localizer,
            () => panel);
    }

    private SelectionModel? selection;

    // Passes everything on, but throws on the n-th remove-from-collection command.
    private sealed class FailingSender(ISender inner, int failOnRemoveNumber) : ISender
    {
        private int removes;

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is RemoveFromCollectionCommand && ++removes == failOnRemoveNumber)
            {
                throw new InvalidOperationException("The library closed.");
            }

            return inner.Send(request, cancellationToken);
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest => inner.Send(request, cancellationToken);

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => inner.Send(request, cancellationToken);

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            inner.CreateStream(request, cancellationToken);

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            inner.CreateStream(request, cancellationToken);
    }

    private (CommandRegistry Registry, SelectionModel Selection) Commands(CollectionMembership membership)
    {
        var commands = new CollectionItemCommands(membership, selection!, app.Services.GetRequiredService<ILibrarySession>(), Localizer);
        return (new CommandRegistry([commands], Localizer, new Commands.FakeCapabilityGate()), selection!);
    }

    private async Task<Id<Domain.Collections.Collection>> CreateAsync(string name)
    {
        var result = await Sender.Send(new CreateCollectionCommand(name, null), Token);
        return result.CollectionId ?? throw new InvalidOperationException("The collection wasn't created.");
    }

    private async Task<IReadOnlyList<Id<MediaItem>>> MembersAsync(Id<Domain.Collections.Collection> collection)
    {
        var members = new List<Id<MediaItem>>();
        foreach (var id in ids)
        {
            var one = await Sender.Send(new GetItemCollectionsQuery([id]), Token);
            if (one.Any(item => item.Collection.Id == collection))
            {
                members.Add(id);
            }
        }

        return members;
    }

    private sealed class FakeNotifications : INotificationService
    {
        public List<Notification> Raised { get; } = [];

        public void Notify(Notification notification) => Raised.Add(notification);
    }
}
