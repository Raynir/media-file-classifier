#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Collections.AddToCollection;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Collections;

/// <summary>
/// The Collections section and its create, rename and delete flows (E11-S02-T02) over a real library in a temporary folder.
/// </summary>
public sealed class CollectionManagementTests : IAsyncDisposable
{
    private readonly FakeCollectionDialogs dialogs = new();
    private readonly TestServices app;

    public CollectionManagementTests()
    {
        app = TestServices.Build(configure: services => services.AddSingleton<ICollectionDialogs>(dialogs));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IOpenLibrary Library => app.Services.GetRequiredService<ILibrarySession>().Current!;

    private ISender Sender => app.Services.GetRequiredService<ISender>();

    private CollectionManager Manager => app.Services.GetRequiredService<CollectionManager>();

    private NavigationSection Section => app.Services.GetRequiredService<NavigationPanelViewModel>().Sections.Single(section => section.Key == CollectionNavigation.SectionKey);

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task Section_WithoutCollections_ShowsOneMutedRowThatCantBeSelected()
    {
        var panel = await OpenPanelAsync();

        var entry = Assert.Single(Section.Entries);
        Assert.Equal("No collections yet. Use + to make one.", entry.Label);
        Assert.True(entry.IsMuted);
        Assert.False(entry.IsSelectable);
        panel.Select(entry);
        Assert.Equal(BrowseScope.All, app.Services.GetRequiredService<LibraryItemsSource>().Scope);
    }

    [Fact]
    public async Task Section_HasTheNewCollectionAction_AndItsHeaderMenu()
    {
        await OpenPanelAsync();

        Assert.True(Section.HasAction);
        Assert.Equal("New collection", Section.ActionLabel);
        Assert.Equal("Icon.Add", Section.ActionIconKey);
        Assert.Equal(["New collection…"], Section.Actions.Select(action => action.Label));
        Assert.Equal(50, Section.Order);
    }

    [Fact]
    public async Task Create_AddsTheCollectionAZ_WithItsCount_AndSelectsIt()
    {
        var panel = await OpenPanelAsync();
        await CreateAsync("wedding");
        await CreateAsync("Archive");
        await CreateAsync("Zoo");

        Assert.Equal(["Archive", "wedding", "Zoo"], Section.Entries.Select(entry => entry.Label));
        Assert.All(Section.Entries, entry => Assert.Equal(0, entry.Count));
        Assert.Equal("0", Section.Entries[0].CountText);
        var created = Section.Entries.Single(entry => entry.Label == "Zoo");
        Assert.Same(created, panel.SelectedEntry);
        Assert.IsType<CollectionScope>(created.Scope);
    }

    [Fact]
    public async Task Create_WhenCancelled_AddsNothing()
    {
        await OpenPanelAsync();
        dialogs.OnName = name =>
        {
            name.CancelCommand.Execute(null);
            return Task.CompletedTask;
        };

        var created = await Manager.CreateAsync();

        Assert.Null(created);
        Assert.Equal("No collections yet. Use + to make one.", Assert.Single(Section.Entries).Label);
    }

    [Fact]
    public async Task Create_WithItems_PutsThemInTheNewCollection()
    {
        await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        dialogs.OnName = name => FakeCollectionDialogs.TypeAndConfirmAsync(name, "Wedding");

        var created = await Manager.CreateAsync(ids.Take(2).ToList());

        Assert.Equal(2, created!.AddedItemIds.Count);
        Assert.Equal(2, Assert.Single(Section.Entries).Count);
    }

    [Fact]
    public async Task Rename_ChangesTheLabel_AndTheOtherNamesStayTaken()
    {
        await OpenPanelAsync();
        await CreateAsync("Wedding");
        await CreateAsync("Wallpapers");
        var wedding = Section.Entries.Single(entry => entry.Label == "Wedding");
        dialogs.OnName = name => FakeCollectionDialogs.TypeAndConfirmAsync(name, "Marriage");

        var renamed = await Manager.RenameAsync(IdOf(wedding), wedding.Label);

        Assert.True(renamed);
        Assert.Equal(["Marriage", "Wallpapers"], Section.Entries.Select(entry => entry.Label));
        var dialog = dialogs.Names[^1];
        Assert.True(dialog.IsRename);
        Assert.Equal("Rename collection", dialog.Title);
    }

    [Fact]
    public async Task Rename_ToANameThatDiffersOnlyInCase_IsAllowed()
    {
        await OpenPanelAsync();
        await CreateAsync("Wedding");
        var wedding = Section.Entries.Single();
        dialogs.OnName = name => FakeCollectionDialogs.TypeAndConfirmAsync(name, "WEDDING");

        await Manager.RenameAsync(IdOf(wedding), wedding.Label);

        Assert.Equal("WEDDING", Assert.Single(Section.Entries).Label);
    }

    [Fact]
    public async Task Rename_ToAnotherCollectionsName_IsRejectedInTheDialog()
    {
        await OpenPanelAsync();
        await CreateAsync("Wedding");
        await CreateAsync("Wallpapers");
        var wedding = Section.Entries.Single(entry => entry.Label == "Wedding");
        dialogs.OnName = name =>
        {
            name.Name = " wallpapers";
            Assert.False(name.IsValid);
            name.CancelCommand.Execute(null);
            return Task.CompletedTask;
        };

        var renamed = await Manager.RenameAsync(IdOf(wedding), wedding.Label);

        Assert.False(renamed);
        Assert.Equal(["Wallpapers", "Wedding"], Section.Entries.Select(entry => entry.Label));
    }

    [Fact]
    public async Task Delete_RemovesTheCollection_AndLeavesEveryItemInTheLibrary()
    {
        await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        await CreateAsync("Wedding");
        var wedding = Section.Entries.Single();
        await Sender.Send(new AddToCollectionCommand(IdOf(wedding), ids), Token);
        var before = await Library.Items.GetByIdsAsync(ids, Token);
        dialogs.DeleteAnswer = true;

        var deleted = await Manager.DeleteAsync(IdOf(wedding), "Wedding");

        Assert.True(deleted);
        Assert.Equal("No collections yet. Use + to make one.", Assert.Single(Section.Entries).Label);
        var after = await Library.Items.GetByIdsAsync(ids, Token);
        Assert.Equal(before.Count, after.Count);
        Assert.All(after, item => Assert.NotEqual(MediaItemStatus.Excluded, item.Status));
        Assert.Equal("Delete \"Wedding\"?", dialogs.Deletes.Single().Question);
        Assert.Equal($"Its {ids.Count} items stay in your library and their files aren't touched. Only the collection goes.", dialogs.Deletes.Single().Explanation);
    }

    [Fact]
    public async Task Delete_WhenTheUserKeepsIt_ChangesNothing()
    {
        await OpenPanelAsync();
        await CreateAsync("Wedding");
        var wedding = Section.Entries.Single();
        dialogs.DeleteAnswer = false;

        var deleted = await Manager.DeleteAsync(IdOf(wedding), "Wedding");

        Assert.False(deleted);
        Assert.Equal("Wedding", Assert.Single(Section.Entries).Label);
        Assert.Equal("It is empty. Only the collection goes.", dialogs.Deletes.Single().Explanation);
    }

    [Fact]
    public async Task Delete_AsksWithTheCurrentCountFromTheLibrary_NotThePanelsCachedOne()
    {
        await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        await CreateAsync("Wedding");
        var wedding = Section.Entries.Single();
        await Sender.Send(new AddToCollectionCommand(IdOf(wedding), ids), Token);
        dialogs.DeleteAnswer = false;

        // The panel's count is debounced and may still say 0.
        await Manager.DeleteAsync(IdOf(wedding), "Wedding");

        Assert.StartsWith($"Its {ids.Count} items", dialogs.Deletes.Single().Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenameAndDeleteCommands_ApplyOnlyWhileACollectionIsSelectedInTheTree_NotWhenAHeaderIs()
    {
        var panel = await OpenPanelAsync();
        await CreateAsync("Wedding");
        var commands = new Ui.Commands.CommandRegistry(
            [new CollectionCommands(
                Manager,
                app.Services.GetRequiredService<Ui.Localization.Localizer>(),
                app.Services.GetRequiredService<ILibrarySession>(),
                () => panel)],
            app.Services.GetRequiredService<Ui.Localization.Localizer>(),
            new Tests.Commands.FakeCapabilityGate());
        Assert.True(commands[CollectionCommands.Rename].IsApplicable);
        Assert.True(commands[CollectionCommands.Delete].IsApplicable);

        panel.SelectedItem = Section;

        Assert.False(commands[CollectionCommands.Rename].IsApplicable);
        Assert.False(commands[CollectionCommands.Delete].IsApplicable);
    }

    [Fact]
    public async Task Delete_OfTheOpenCollection_ReturnsTheBrowserToAllMedia()
    {
        var panel = await OpenPanelAsync();
        await CreateAsync("Wedding");
        var wedding = Section.Entries.Single();
        Assert.Same(wedding, panel.SelectedEntry);
        dialogs.DeleteAnswer = true;

        await Manager.DeleteAsync(IdOf(wedding), "Wedding");

        Assert.Equal(BrowseScope.All, app.Services.GetRequiredService<LibraryItemsSource>().Scope);
        Assert.Equal("All media", panel.SelectedEntry!.Label);
    }

    [Fact]
    public async Task OpeningACollection_BrowsesItsMembers_MissingOnesIncluded_AndNoOthers()
    {
        var panel = await OpenPanelAsync();
        var ids = await ItemIdsAsync();
        var items = await Library.Items.GetByIdsAsync(ids, Token);
        var missing = items[0];
        missing.ChangeStatus(MediaItemStatus.Missing, DateTimeOffset.UtcNow);
        await Library.Items.UpdateAsync(missing, Token);
        await CreateAsync("Wedding");
        var wedding = Section.Entries.Single();
        await Sender.Send(new AddToCollectionCommand(IdOf(wedding), [ids[0], ids[1]]), Token);

        panel.Select(wedding);

        var source = app.Services.GetRequiredService<LibraryItemsSource>();
        Assert.Equal(2, await source.CountAsync(Token));
        Assert.Equal(ids.Count, await Sender.Send(new CountLibraryItemsQuery(BrowseScope.All.ToFilter(DateTimeOffset.UtcNow)), Token));
    }

    [Fact]
    public async Task EntryActions_AreOpenRenameDelete_WithTheirKeys()
    {
        await OpenPanelAsync();
        await CreateAsync("Wedding");

        var actions = Section.Entries.Single().Actions;

        Assert.Equal(["Open", "New sub-collection…", "Move to…", "Rename…", "Delete…"], actions.Select(action => action.Label));
        Assert.Equal([null, null, null, Avalonia.Input.Key.F2, Avalonia.Input.Key.Delete], actions.Select(action => action.Key));
    }

    private static Id<Domain.Collections.Collection> IdOf(NavigationEntry entry) => ((CollectionScope)entry.Scope!).CollectionId;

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

    private async Task CreateAsync(string text)
    {
        dialogs.OnName = name => FakeCollectionDialogs.TypeAndConfirmAsync(name, text);
        var made = await Manager.CreateAsync();
        Assert.True(made is not null, dialogs.Names[^1].Error);
    }
}
