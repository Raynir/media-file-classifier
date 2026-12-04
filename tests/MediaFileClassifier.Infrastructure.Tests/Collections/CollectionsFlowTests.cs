using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.UseCases;
using MediaFileClassifier.UseCases.Collections;
using MediaFileClassifier.UseCases.Collections.AddToCollection;
using MediaFileClassifier.UseCases.Collections.CreateCollection;
using MediaFileClassifier.UseCases.Collections.DeleteCollection;
using MediaFileClassifier.UseCases.Collections.GetCollections;
using MediaFileClassifier.UseCases.Collections.GetItemCollections;
using MediaFileClassifier.UseCases.Collections.RemoveFromCollection;
using MediaFileClassifier.UseCases.Collections.RenameCollection;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Collections;

/// <summary>
/// Tests for the collection use cases (E11-S02-T01) against a real library: create, rename, delete, adding and removing
/// items, the lists and the notifications.
/// </summary>
public sealed class CollectionsFlowTests : IAsyncLifetime
{
    private readonly List<CollectionsChanged> published = [];
    private LibraryTestBed bed = null!;
    private TestSession session = null!;
    private ServiceProvider services = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ISender Sender => services.GetRequiredService<ISender>();

    public async ValueTask InitializeAsync()
    {
        bed = await LibraryTestBed.CreateAsync();
        session = new TestSession(bed.Library);
        services = new ServiceCollection()
            .AddSingleton<ILibrarySession>(session)
            .AddSingleton<TimeProvider>(bed.Clock)
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddUseCases()
            .AddSingleton<INotificationHandler<CollectionsChanged>>(new Recorder(published))
            .BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        await services.DisposeAsync();
        await bed.DisposeAsync();
    }

    [Fact]
    public async Task Create_WithItems_CreatesItAddsThemAndPublishesOnce()
    {
        var (first, second) = (await AddItemAsync(1), await AddItemAsync(2));

        var result = await Sender.Send(new CreateCollectionCommand(" Wedding ", [second, first, Id<MediaItem>.New()]), Token);

        Assert.Null(result.Error);
        Assert.Equal([second, first], result.AddedItemIds);
        var collection = Assert.Single(await Sender.Send(new GetCollectionsQuery(), Token));
        Assert.Equal((result.CollectionId!.Value, "Wedding", 2), (collection.Id, collection.Name, collection.ItemCount));
        var change = Assert.Single(published);
        Assert.Equal(CollectionChange.Collections | CollectionChange.Memberships, change.Change);
        Assert.Equal([second, first], change.ItemIds);
    }

    [Theory]
    [InlineData("", CollectionNameError.Blank)]
    [InlineData("   ", CollectionNameError.Blank)]
    [InlineData("wedding", CollectionNameError.Taken)]
    public async Task Create_UnusableName_IsRefusedWithTheReason(string name, CollectionNameError error)
    {
        await Sender.Send(new CreateCollectionCommand("Wedding"), Token);
        published.Clear();

        var result = await Sender.Send(new CreateCollectionCommand(name), Token);

        Assert.Equal((null, error), (result.CollectionId, result.Error));
        Assert.Single(await Sender.Send(new GetCollectionsQuery(), Token));
        Assert.Empty(published);
    }

    [Fact]
    public async Task Create_NameAtAndOverTheLimit_OnlyTheLongerIsRefused()
    {
        Assert.Null((await Sender.Send(new CreateCollectionCommand(new string('a', Collection.MaxNameLength)), Token)).Error);
        Assert.Equal(CollectionNameError.TooLong, (await Sender.Send(new CreateCollectionCommand(new string('b', Collection.MaxNameLength + 1)), Token)).Error);
    }

    [Fact]
    public async Task Rename_FreeName_RenamesAndPublishes()
    {
        var id = await CreateAsync("Wedding");

        var result = await Sender.Send(new RenameCollectionCommand(id, "Wedding 2026"), Token);

        Assert.Equal(new RenameCollectionResult(true, null), result);
        Assert.Equal("Wedding 2026", Assert.Single(await Sender.Send(new GetCollectionsQuery(), Token)).Name);
        Assert.Equal(CollectionChange.Collections, Assert.Single(published).Change);
    }

    [Fact]
    public async Task Rename_TakenBlankOrUnknown_ChangesNothing()
    {
        var id = await CreateAsync("Wedding");
        await CreateAsync("Wallpapers");

        Assert.Equal(CollectionNameError.Taken, (await Sender.Send(new RenameCollectionCommand(id, "WALLPAPERS"), Token)).Error);
        Assert.Equal(CollectionNameError.Blank, (await Sender.Send(new RenameCollectionCommand(id, " "), Token)).Error);
        Assert.Equal(RenameCollectionResult.NotFound, await Sender.Send(new RenameCollectionCommand(Id<Collection>.New(), "Other"), Token));

        Assert.Contains(await Sender.Send(new GetCollectionsQuery(), Token), collection => collection.Name == "Wedding");
        Assert.Empty(published);
    }

    [Fact]
    public async Task Delete_KeepsTheItemsTheirFilesAndOtherCollections()
    {
        var item = await AddItemAsync(1);
        var wedding = await CreateAsync("Wedding", item);
        var wallpapers = await CreateAsync("Wallpapers", item);

        Assert.True(await Sender.Send(new DeleteCollectionCommand(wedding), Token));

        var left = Assert.Single(await Sender.Send(new GetItemCollectionsQuery([item]), Token));
        Assert.Equal(wallpapers, left.Collection.Id);
        Assert.Single(await bed.Library.Items.GetSummariesByIdsAsync([item], Token));
        Assert.Equal(CollectionChange.Collections | CollectionChange.Memberships, Assert.Single(published).Change);
        Assert.False(await Sender.Send(new DeleteCollectionCommand(wedding), Token));
    }

    [Fact]
    public async Task AddAndRemove_AreIdempotentAndPublishOnlyWhenSomethingChanged()
    {
        var (first, second) = (await AddItemAsync(1), await AddItemAsync(2));
        var id = await CreateAsync("Wedding");

        Assert.Equal([first, second], await Sender.Send(new AddToCollectionCommand(id, [first, second]), Token));
        Assert.Empty(await Sender.Send(new AddToCollectionCommand(id, [first, second]), Token));
        Assert.Equal([second], await Sender.Send(new RemoveFromCollectionCommand(id, [second]), Token));
        Assert.Empty(await Sender.Send(new RemoveFromCollectionCommand(id, [second]), Token));

        Assert.Equal(
            [(CollectionChange.Memberships, 2), (CollectionChange.Memberships, 1)],
            published.Select(change => (change.Change, change.ItemIds.Count)));
        Assert.Equal(1, Assert.Single(await Sender.Send(new GetCollectionsQuery(), Token)).ItemCount);
    }

    [Fact]
    public async Task AddToCollection_UnknownCollection_AddsNothing() =>
        Assert.Empty(await Sender.Send(new AddToCollectionCommand(Id<Collection>.New(), [await AddItemAsync(1)]), Token));

    [Fact]
    public async Task GetCollections_ByNameIgnoresCase_AndRecentPutsTheLastUsedFirstWithALimit()
    {
        var item = await AddItemAsync(1);
        var zoo = await CreateAsync("zoo");
        bed.Clock.Tick();
        await CreateAsync("Beach");
        bed.Clock.Tick();
        await CreateAsync("apple");
        bed.Clock.Tick();
        await Sender.Send(new AddToCollectionCommand(zoo, [item]), Token);

        var byName = await Sender.Send(new GetCollectionsQuery(), Token);
        var recent = await Sender.Send(new GetCollectionsQuery(CollectionOrder.Recent, Limit: 2), Token);

        Assert.Equal(["apple", "Beach", "zoo"], byName.Select(collection => collection.Name));
        Assert.Equal(["zoo", "apple"], recent.Select(collection => collection.Name));
    }

    [Fact]
    public async Task GetItemCollections_SeveralItems_CountsHowManyEachCollectionHolds()
    {
        var (first, second, other) = (await AddItemAsync(1), await AddItemAsync(2), await AddItemAsync(3));
        await CreateAsync("Wedding", first, second);
        await CreateAsync("Wallpapers", first);
        await CreateAsync("Unrelated", other);

        var collections = await Sender.Send(new GetItemCollectionsQuery([first, second]), Token);

        Assert.Equal([("Wallpapers", 1), ("Wedding", 2)], collections.Select(entry => (entry.Collection.Name, entry.MemberCount)));
    }

    [Fact]
    public async Task NoLibraryOpen_CommandsDoNothing()
    {
        await session.SetCurrentAsync(null);

        Assert.Equal(CreateCollectionResult.NoLibrary, await Sender.Send(new CreateCollectionCommand("Wedding"), Token));
        Assert.Empty(await Sender.Send(new GetCollectionsQuery(), Token));
        Assert.Empty(await Sender.Send(new AddToCollectionCommand(Id<Collection>.New(), [Id<MediaItem>.New()]), Token));
        Assert.False(await Sender.Send(new DeleteCollectionCommand(Id<Collection>.New()), Token));
        Assert.Empty(published);
    }

    private async Task<Id<Collection>> CreateAsync(string name, params Id<MediaItem>[] itemIds)
    {
        var result = await Sender.Send(new CreateCollectionCommand(name, itemIds), Token);
        published.Clear();
        return result.CollectionId ?? throw new InvalidOperationException($"Couldn't create {name}: {result.Error}");
    }

    private async Task<Id<MediaItem>> AddItemAsync(int number)
    {
        var item = bed.NewItem(number);
        await bed.Library.Items.AddAsync(item, Token);
        return item.Id;
    }

    private sealed class Recorder(List<CollectionsChanged> published) : INotificationHandler<CollectionsChanged>
    {
        public Task Handle(CollectionsChanged notification, CancellationToken cancellationToken)
        {
            lock (published)
            {
                published.Add(notification);
            }

            return Task.CompletedTask;
        }
    }
}
