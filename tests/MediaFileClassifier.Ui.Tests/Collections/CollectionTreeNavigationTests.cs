using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Collections.CreateCollection;
using MediaFileClassifier.UseCases.Collections.GetCollections;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Collections;

/// <summary>
/// The Collections tree in the navigation panel (E11-S04-T02, D706, D707): nesting, expand state, drag-and-drop re-parenting
/// with its errors, New sub-collection… and Move to…, over a real library in a temporary folder.
/// </summary>
public sealed class CollectionTreeNavigationTests : IAsyncDisposable
{
    private readonly FakeCollectionDialogs dialogs = new();
    private readonly FakeNotifications notifications = new();
    private readonly TestServices app;

    public CollectionTreeNavigationTests()
    {
        app = TestServices.Build(configure: services =>
        {
            services.AddSingleton<ICollectionDialogs>(dialogs);
        });
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ISender Sender => app.Services.GetRequiredService<ISender>();

    private NavigationPanelViewModel Panel => app.Services.GetRequiredService<NavigationPanelViewModel>();

    private NavigationSection Section => Panel.Sections.Single(section => section.Key == CollectionNavigation.SectionKey);

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task Tree_NestsSubCollections_SortedAZ_WithOwnCounts_AndPathTooltips()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        var japan = await AddAsync("Japan 2025", trips);
        await AddAsync("Italy 2024", trips);
        await AddAsync("Tokyo", japan);
        await AddAsync("Wedding");
        await Panel.RefreshAsync();

        Assert.Equal(["Trips", "Wedding"], Section.Entries.Select(entry => entry.Label));
        var tripsEntry = Section.Entries[0];
        Assert.Equal(["Italy 2024", "Japan 2025"], tripsEntry.Children.Select(entry => entry.Label));
        var tokyo = Panel.FindCollection(Id("Tokyo", await ListAsync()))!;
        Assert.Equal("Trips / Japan 2025 / Tokyo · 0", tokyo.ToolTip);
        Assert.Equal(0, tokyo.Count);
        Assert.Equal("Trips · 0 items · 0 in sub-collections", tripsEntry.ToolTip);
        Assert.Equal("Wedding · 0", Section.Entries[1].ToolTip);
    }

    [Fact]
    public async Task ExpandState_IsStoredWithTheLibrary_AndRestoredWhenTheTreeIsBuilt()
    {
        var store = app.Services.GetRequiredService<ISettingsStore>();
        await OpenLibraryAsync();
        var trips = await AddAsync("Trips");
        await AddAsync("Italy", trips);
        await AddAsync("Other");
        store.SetValue(KnownSettings.CollectionsExpanded, trips.Value.ToString());

        await Panel.ActivateAsync();

        var tripsEntry = Section.Entries.Single(entry => entry.Label == "Trips");
        Assert.True(tripsEntry.IsExpanded);
        Assert.False(Section.Entries.Single(entry => entry.Label == "Other").IsExpanded);

        tripsEntry.IsExpanded = false;
        Assert.Equal(string.Empty, store.Get(KnownSettings.CollectionsExpanded));
        tripsEntry.IsExpanded = true;
        Assert.Equal(trips.Value.ToString(), store.Get(KnownSettings.CollectionsExpanded));
    }

    [Fact]
    public async Task ExpandState_ForgetsEveryCollection_WhenTheLastOneIsDeleted()
    {
        var store = app.Services.GetRequiredService<ISettingsStore>();
        await OpenLibraryAsync();
        var trips = await AddAsync("Trips");
        await AddAsync("Italy", trips);
        store.SetValue(KnownSettings.CollectionsExpanded, trips.Value.ToString());
        await Panel.ActivateAsync();
        Assert.True(Panel.FindCollection(trips)!.IsExpanded);

        await Sender.Send(new UseCases.Collections.DeleteParentCollection.DeleteParentCollectionCommand(trips, SubCollectionsOnDelete.Delete), Token);
        await Panel.RefreshAsync();

        Assert.Equal(string.Empty, store.Get(KnownSettings.CollectionsExpanded));
    }

    [Fact]
    public async Task Selecting_ASubCollectionFromElsewhere_ExpandsItsAncestors()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        var japan = await AddAsync("Japan", trips);
        var tokyo = await AddAsync("Tokyo", japan);
        await Panel.RefreshAsync();
        Assert.All(Section.Entries, entry => Assert.False(entry.IsExpanded));

        var entry = Panel.SelectEntry(CollectionNavigation.SectionKey, tokyo.ToString());

        Assert.Same(entry, Panel.SelectedEntry);
        Assert.True(Panel.FindCollection(trips)!.IsExpanded);
        Assert.True(Panel.FindCollection(japan)!.IsExpanded);
        Assert.False(entry!.IsExpanded);
    }

    [Fact]
    public async Task DropCollection_OnAParent_MovesIt_ToastsWithUndo_AndKeepsItSelected()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        var kyoto = await AddAsync("Kyoto");
        await Panel.RefreshAsync();
        Panel.Select(Panel.FindCollection(kyoto));
        var kyotoEntry = Panel.FindCollection(kyoto)!;
        var payload = new CollectionDragPayload(kyoto, "Kyoto");
        var tripsEntry = Panel.FindCollection(trips)!;

        var hint = tripsEntry.CollectionDropRule!(payload);
        var (mover, membership) = Own();
        await mover.MoveAsync(kyoto, "Kyoto", trips, "Trips");

        Assert.True(hint.IsAllowed);
        Assert.Equal("Move Kyoto into Trips", hint.Text);
        Assert.Equal(["Trips"], Section.Entries.Select(entry => entry.Label));
        Assert.Same(kyotoEntry, tripsEntry.Children.Single());
        Assert.Same(kyotoEntry, Panel.SelectedEntry);
        Assert.True(tripsEntry.IsExpanded);
        var toast = Assert.Single(notifications.Raised);
        Assert.Equal("Moved Kyoto into Trips", toast.Message);
        Assert.Equal(Ui.Collections.CollectionMembership.UndoCommandId, toast.Action!.CommandId);

        await membership.UndoLastAsync();

        Assert.Equal(["Kyoto", "Trips"], Section.Entries.Select(entry => entry.Label));
        Assert.Empty(tripsEntry.Children);
    }

    [Fact]
    public async Task DropCollection_OnTheHeader_MovesItToTheTopLevel()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        var kyoto = await AddAsync("Kyoto", trips);
        await Panel.RefreshAsync();
        var payload = new CollectionDragPayload(kyoto, "Kyoto");

        var hint = Section.CollectionDropRule!(payload);
        await Section.DropCollection!(payload);

        Assert.Equal(new CollectionDropHint(true, "Move Kyoto to the top level"), hint);
        Assert.Equal(["Kyoto", "Trips"], Section.Entries.Select(entry => entry.Label));
    }

    [Fact]
    public async Task DropRule_RefusesItsOwnSubtree_WithAReason_AndIgnoresDropsThatChangeNothing()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        var japan = await AddAsync("Japan", trips);
        var tokyo = await AddAsync("Tokyo", japan);
        await Panel.RefreshAsync();
        var payload = new CollectionDragPayload(trips, "Trips");

        var intoDescendant = Panel.FindCollection(tokyo)!.CollectionDropRule!(payload);
        var intoChild = Panel.FindCollection(japan)!.CollectionDropRule!(payload);
        var ontoItself = Panel.FindCollection(trips)!.CollectionDropRule!(payload);
        var toTopLevelAlready = Section.CollectionDropRule!(payload);
        var intoCurrentParent = Panel.FindCollection(trips)!.CollectionDropRule!(new CollectionDragPayload(japan, "Japan"));

        Assert.Equal(new CollectionDropHint(false, "Can't move into its own sub-collection"), intoDescendant);
        Assert.Equal(new CollectionDropHint(false, "Can't move into its own sub-collection"), intoChild);
        Assert.Equal(new CollectionDropHint(false, string.Empty), ontoItself);
        Assert.Equal(new CollectionDropHint(false, string.Empty), toTopLevelAlready);
        Assert.Equal(new CollectionDropHint(false, string.Empty), intoCurrentParent);
    }

    [Fact]
    public async Task Move_WhenTheTargetHasASiblingOfThatName_ToastsAndChangesNothing()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        await AddAsync("Kyoto", trips);
        var kyoto = await AddAsync("kyoto");
        await Panel.RefreshAsync();

        await Own().Mover.MoveAsync(kyoto, "kyoto", trips, "Trips");

        Assert.Equal(["kyoto", "Trips"], Section.Entries.Select(entry => entry.Label));
        var toast = Assert.Single(notifications.Raised);
        Assert.Equal("Trips already has a collection named kyoto.", toast.Message);
        Assert.Equal(NotificationSeverity.Warning, toast.Severity);
        Assert.Null(toast.Action);
    }

    [Fact]
    public async Task Move_IntoItsOwnDescendant_IsRefusedByTheDataLayerToo()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        var japan = await AddAsync("Japan", trips);
        await Panel.RefreshAsync();

        var moved = await Own().Mover.MoveAsync(trips, "Trips", japan, "Japan");

        Assert.False(moved);
        Assert.Equal("Can't move into its own sub-collection", notifications.Raised.Single().Message);
        Assert.Equal(["Trips"], Section.Entries.Select(entry => entry.Label));
    }

    [Fact]
    public async Task NewSubCollection_AsksForANameInTheParent_AndAllowsANameUsedUnderAnotherParent()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        var other = await AddAsync("Other");
        await AddAsync("Italy", other);
        await Panel.RefreshAsync();
        dialogs.OnName = name => FakeCollectionDialogs.TypeAndConfirmAsync(name, "Italy");

        var created = await app.Services.GetRequiredService<CollectionManager>().CreateAsync(parentId: trips, parentName: "Trips");

        Assert.NotNull(created);
        Assert.Equal("New sub-collection in Trips", dialogs.Names.Single().Title);
        var tripsEntry = Panel.FindCollection(trips)!;
        Assert.Equal(["Italy"], tripsEntry.Children.Select(entry => entry.Label));
        Assert.Same(tripsEntry.Children.Single(), Panel.SelectedEntry);
        Assert.True(tripsEntry.IsExpanded);
    }

    [Fact]
    public async Task NewSubCollection_WithANameTakenBesideIt_IsRejectedInTheDialog()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        await AddAsync("Italy", trips);
        dialogs.OnName = async name =>
        {
            name.Name = "ITALY";
            await Task.CompletedTask;
        };

        var created = await app.Services.GetRequiredService<CollectionManager>().CreateAsync(parentId: trips, parentName: "Trips");

        Assert.Null(created);
        Assert.False(dialogs.Names.Single().IsValid);
    }

    [Fact]
    public async Task MoveTo_ListsTheTree_DimsItselfItsDescendantsAndItsParent_AndMovesToTheChoice()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        var japan = await AddAsync("Japan", trips);
        await AddAsync("Tokyo", japan);
        var wedding = await AddAsync("Wedding");
        await Panel.RefreshAsync();
        dialogs.OnMove = picker =>
        {
            picker.SelectedRow = picker.Rows.Single(row => row.Name == "Wedding");
            picker.MoveCommand.Execute(null);
        };

        var moved = await app.Services.GetRequiredService<CollectionMover>().MoveToAsync(japan, "Japan");

        Assert.True(moved);
        var picker = dialogs.Moves.Single();
        Assert.Equal("Move \"Japan\" to", picker.Title);
        Assert.Equal(["Top level", "Trips", "Japan", "Tokyo", "Wedding"], picker.Rows.Select(row => row.Name));
        Assert.Equal([true, false, false, false, true], picker.Rows.Select(row => row.IsEnabled));
        Assert.Equal(["Japan"], Panel.FindCollection(wedding)!.Children.Select(entry => entry.Label));
        Assert.Empty(Panel.FindCollection(trips)!.Children);
    }

    [Fact]
    public async Task MoveTo_Cancelled_ChangesNothing()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        var japan = await AddAsync("Japan", trips);
        await Panel.RefreshAsync();

        var moved = await app.Services.GetRequiredService<CollectionMover>().MoveToAsync(japan, "Japan");

        Assert.False(moved);
        Assert.Empty(notifications.Raised);
        Assert.Equal(["Japan"], Panel.FindCollection(trips)!.Children.Select(entry => entry.Label));
    }

    [Fact]
    public async Task IncludeSubCollections_IsOnByDefaultForAParent_SwitchesTheOpenScope_AndNeverAppliesToALeaf()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        var italy = await AddAsync("Italy", trips);
        await Panel.RefreshAsync();
        var source = app.Services.GetRequiredService<UseCases.Browsing.LibraryItems.LibraryItemsSource>();
        var manager = app.Services.GetRequiredService<CollectionManager>();

        Panel.SelectEntry(CollectionNavigation.SectionKey, trips.ToString());
        Assert.Equal(new CollectionScope(trips, IncludeSubCollections: true), source.Scope);

        Assert.True(await manager.SetIncludeSubCollectionsAsync(trips, include: false));
        Assert.Equal(new CollectionScope(trips), source.Scope);
        Assert.Same(Panel.FindCollection(trips), Panel.SelectedEntry);

        Assert.True(await manager.SetIncludeSubCollectionsAsync(trips, include: true));
        Assert.Equal(new CollectionScope(trips, IncludeSubCollections: true), source.Scope);

        Panel.SelectEntry(CollectionNavigation.SectionKey, italy.ToString());
        Assert.Equal(new CollectionScope(italy), source.Scope);
    }

    [Fact]
    public async Task RailMark_IsForParentsOnly_AndFollowsTheirSubCollections()
    {
        await StartAsync();
        var trips = await AddAsync("Trips");
        var wedding = await AddAsync("Wedding");
        await Panel.RefreshAsync();

        Assert.False(Panel.FindCollection(trips)!.IsParent);
        Assert.False(Panel.FindCollection(wedding)!.IsParent);

        var italy = await AddAsync("Italy", trips);
        await Panel.RefreshAsync();

        Assert.True(Panel.FindCollection(trips)!.IsParent);
        Assert.False(Panel.FindCollection(wedding)!.IsParent);
        Assert.False(Panel.FindCollection(italy)!.IsParent);
        Assert.NotNull(Panel.FindCollection(trips)!.ToolTipText);
        Assert.Null(Panel.FindCollection(wedding)!.ToolTipText);

        await Sender.Send(new UseCases.Collections.DeleteParentCollection.DeleteParentCollectionCommand(italy, SubCollectionsOnDelete.Delete), Token);
        await Panel.RefreshAsync();

        Assert.False(Panel.FindCollection(trips)!.IsParent);
    }

    [Fact]
    public async Task Entry_HasTheTreeActionsInTheContextMenu()
    {
        await StartAsync();
        await AddAsync("Trips");
        await Panel.RefreshAsync();

        Assert.Equal(
            ["Open", "New sub-collection…", "Move to…", "Rename…", "Delete…"],
            Section.Entries.Single().Actions.Select(action => action.Label));
    }

    private static Id<Collection> Id(string name, IReadOnlyList<CollectionSummary> all) => all.Single(collection => collection.Name == name).Id;

    // The real notification service hands toasts to the UI thread; these tests read them from a mover and membership of
    // their own, which report to the fake.
    private (CollectionMover Mover, Ui.Collections.CollectionMembership Membership) Own()
    {
        var sp = app.Services;
        Func<NavigationPanelViewModel> panel = () => Panel;
        var membership = new Ui.Collections.CollectionMembership(
            Sender,
            sp.GetRequiredService<Ui.Browser.SelectionModel>(),
            notifications,
            dialogs,
            sp.GetRequiredService<CollectionManager>(),
            sp.GetRequiredService<Ui.Localization.Localizer>(),
            panel);
        return (new CollectionMover(Sender, dialogs, membership, sp.GetRequiredService<Ui.Localization.Localizer>(), panel), membership);
    }

    private async Task OpenLibraryAsync() => await Sender.Send(new CreateLibraryCommand("Family", app.Root), Token);

    private async Task StartAsync()
    {
        await OpenLibraryAsync();
        await Panel.ActivateAsync();
    }

    private async Task<IReadOnlyList<CollectionSummary>> ListAsync() => await Sender.Send(new GetCollectionsQuery(), Token);

    private async Task<Id<Collection>> AddAsync(string name, Id<Collection>? parent = null)
    {
        var result = await Sender.Send(new CreateCollectionCommand(name, null, parent), Token);
        return result.CollectionId ?? throw new InvalidOperationException(result.Error?.ToString());
    }

    private sealed class FakeNotifications : INotificationService
    {
        public List<Notification> Raised { get; } = [];

        public void Notify(Notification notification) => Raised.Add(notification);
    }
}
