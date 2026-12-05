using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.UseCases;
using MediaFileClassifier.UseCases.Collections;
using MediaFileClassifier.UseCases.Collections.CreateCollection;
using MediaFileClassifier.UseCases.Collections.DeleteParentCollection;
using MediaFileClassifier.UseCases.Collections.GetCollectionItems;
using MediaFileClassifier.UseCases.Collections.GetCollectionPath;
using MediaFileClassifier.UseCases.Collections.GetCollectionTree;
using MediaFileClassifier.UseCases.Collections.MoveCollection;
using MediaFileClassifier.UseCases.Collections.SetIncludeSubCollections;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Collections;

/// <summary>
/// Tests for the nested collection use cases (E11-S04-T01, and the delete modes of T04) against a real library: creating
/// sub-collections, moving, the tree, paths, a parent's items and deleting a parent.
/// </summary>
public sealed class CollectionTreeFlowTests : IAsyncLifetime
{
    private readonly List<CollectionsChanged> published = [];
    private LibraryTestBed bed = null!;
    private ServiceProvider services = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ISender Sender => services.GetRequiredService<ISender>();

    public async ValueTask InitializeAsync()
    {
        bed = await LibraryTestBed.CreateAsync();
        services = new ServiceCollection()
            .AddSingleton<ILibrarySession>(new TestSession(bed.Library))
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
    public async Task CreateSubCollection_UnderAParent_NamesUniqueOnlyAmongSiblings()
    {
        var trips = await CreateAsync("Trips");
        var other = await CreateAsync("Other");

        var italy = await Sender.Send(new CreateCollectionCommand("Italy", null, trips), Token);
        var otherItaly = await Sender.Send(new CreateCollectionCommand("italy", null, other), Token);
        var clash = await Sender.Send(new CreateCollectionCommand("ITALY", null, trips), Token);

        Assert.NotNull(italy.CollectionId);
        Assert.NotNull(otherItaly.CollectionId);
        Assert.Equal(CollectionNameError.Taken, clash.Error);
        Assert.Equal(trips, (await bed.Library.Collections.GetAsync(italy.CollectionId!.Value, Token))?.ParentId);
        Assert.Equal([italy.CollectionId!.Value, otherItaly.CollectionId!.Value], published.Select(change => Assert.Single(change.CollectionIds)));
    }

    [Fact]
    public async Task CreateSubCollection_ParentGone_CreatesNothing()
    {
        var result = await Sender.Send(new CreateCollectionCommand("Italy", null, Id<Collection>.New()), Token);

        Assert.Null(result.CollectionId);
        Assert.Null(result.Error);
        Assert.Empty(published);
        Assert.Empty(await Sender.Send(new GetCollectionTreeQuery(), Token));
    }

    [Fact]
    public async Task Move_PublishesAndReturnsTheOldParentForUndo()
    {
        var trips = await CreateAsync("Trips");
        var other = await CreateAsync("Other");
        var kyoto = await CreateAsync("Kyoto", trips);

        var moved = await Sender.Send(new MoveCollectionCommand(kyoto, other), Token);
        var undone = await Sender.Send(new MoveCollectionCommand(kyoto, moved.PreviousParentId), Token);

        Assert.True(moved.Moved);
        Assert.Equal(trips, moved.PreviousParentId);
        Assert.True(undone.Moved);
        Assert.Equal(other, undone.PreviousParentId);
        Assert.Equal(2, published.Count);
        Assert.All(published, change => Assert.Equal((CollectionChange.Collections | CollectionChange.Memberships, kyoto), (change.Change, Assert.Single(change.CollectionIds))));
    }

    [Fact]
    public async Task Move_Refused_PublishesNothing()
    {
        var trips = await CreateAsync("Trips");
        var japan = await CreateAsync("Japan", trips);

        Assert.Equal(CollectionMoveOutcome.Cycle, (await Sender.Send(new MoveCollectionCommand(trips, japan), Token)).Outcome);
        Assert.Equal(CollectionMoveOutcome.Unchanged, (await Sender.Send(new MoveCollectionCommand(japan, trips), Token)).Outcome);
        Assert.Equal(CollectionMoveOutcome.NotFound, (await Sender.Send(new MoveCollectionCommand(Id<Collection>.New(), null), Token)).Outcome);

        Assert.Empty(published);
    }

    [Fact]
    public async Task Tree_SortsSiblings_AndCountsOwnTotalAndDescendants()
    {
        var (shared, inItaly, inRome, other) = (await AddItemAsync(1), await AddItemAsync(2), await AddItemAsync(3), await AddItemAsync(4));
        var trips = await CreateAsync("Trips", null, shared);
        var japan = await CreateAsync("japan", trips);
        var italy = await CreateAsync("Italy", trips, inItaly, shared);
        var rome = await CreateAsync("Rome", italy, inRome);
        await CreateAsync("Wedding", null, other);
        await CreateAsync("Albums");

        var roots = await Sender.Send(new GetCollectionTreeQuery(), Token);

        Assert.Equal(["Albums", "Trips", "Wedding"], roots.Select(node => node.Collection.Name));
        var tripsNode = roots[1];
        Assert.Equal(["Italy", "japan"], tripsNode.Children.Select(node => node.Collection.Name));
        Assert.Equal((1, 3, 2, 3), (tripsNode.Collection.ItemCount, tripsNode.TotalItemCount, tripsNode.SubCollectionItemCount, tripsNode.DescendantCount));
        var italyNode = tripsNode.Children[0];
        Assert.Equal((italy, 1, 2, 3, 1), (italyNode.Collection.Id, italyNode.Depth, italyNode.Collection.ItemCount, italyNode.TotalItemCount, italyNode.DescendantCount));
        Assert.Equal((rome, 2, 0), (italyNode.Children[0].Collection.Id, italyNode.Children[0].Depth, italyNode.Children[0].DescendantCount));
        Assert.Equal((japan, 0, 0), (tripsNode.Children[1].Collection.Id, tripsNode.Children[1].TotalItemCount, tripsNode.Children[1].SubCollectionItemCount));
    }

    [Fact]
    public async Task Path_NamesEveryLevel()
    {
        var trips = await CreateAsync("Trips");
        var japan = await CreateAsync("Japan 2025", trips);
        var tokyo = await CreateAsync("Tokyo", japan);

        var path = await Sender.Send(new GetCollectionPathQuery(tokyo), Token);

        Assert.Equal("Trips / Japan 2025 / Tokyo", string.Join(" / ", path.Select(collection => collection.Name)));
    }

    [Fact]
    public async Task Items_OwnFirst_ThenSubCollectionsByName_EachItemOnce()
    {
        var items = new Id<MediaItem>[6];
        for (var index = 0; index < items.Length; index++)
        {
            items[index] = await AddItemAsync(index + 1);
        }

        var trips = await CreateAsync("Trips", null, items[1], items[0]);
        var japan = await CreateAsync("Japan", trips, items[2], items[0]);
        var italy = await CreateAsync("Italy", trips, items[3]);
        await CreateAsync("Rome", italy, items[4]);
        await CreateAsync("Other", null, items[5]);

        var all = await Sender.Send(new GetCollectionItemsQuery(trips), Token);
        var own = await Sender.Send(new GetCollectionItemsQuery(trips, IncludeSubCollections: false), Token);

        Assert.Equal([items[1], items[0], items[3], items[4], items[2]], all.Select(membership => membership.ItemId));
        Assert.Equal([trips, trips, italy], all.Take(3).Select(membership => membership.CollectionId));
        Assert.Equal(japan, all[^1].CollectionId);
        Assert.Equal([items[1], items[0]], own.Select(membership => membership.ItemId));
        Assert.Empty(await Sender.Send(new GetCollectionItemsQuery(Id<Collection>.New()), Token));
    }

    [Fact]
    public async Task IncludeSubCollections_StoredSettingDecidesTheItems()
    {
        var (own, inChild) = (await AddItemAsync(1), await AddItemAsync(2));
        var trips = await CreateAsync("Trips", null, own);
        await CreateAsync("Italy", trips, inChild);

        Assert.True(await Sender.Send(new SetIncludeSubCollectionsCommand(trips, false), Token));

        Assert.Equal(CollectionChange.Collections | CollectionChange.Memberships, Assert.Single(published).Change);
        Assert.Equal([own], (await Sender.Send(new GetCollectionItemsQuery(trips), Token)).Select(membership => membership.ItemId));
        Assert.False((await Sender.Send(new GetCollectionTreeQuery(), Token))[0].Collection.IncludeSubCollections);
        Assert.False(await Sender.Send(new SetIncludeSubCollectionsCommand(Id<Collection>.New(), true), Token));
    }

    [Theory]
    [InlineData(SubCollectionsOnDelete.MoveUp)]
    [InlineData(SubCollectionsOnDelete.Delete)]
    public async Task DeleteParent_EitherWay_KeepsEveryItemAndPublishesTheCollections(SubCollectionsOnDelete mode)
    {
        var (first, second) = (await AddItemAsync(1), await AddItemAsync(2));
        var trips = await CreateAsync("Trips", null, first);
        var italy = await CreateAsync("Italy", trips, second);
        var rome = await CreateAsync("Rome", italy, first);

        var result = await Sender.Send(new DeleteParentCollectionCommand(trips, mode), Token);

        Assert.True(result.Deleted);
        Assert.Equal(2, (await bed.Library.Items.GetSummariesByIdsAsync([first, second], Token)).Count);
        var change = Assert.Single(published);
        Assert.Equal(CollectionChange.Collections | CollectionChange.Memberships, change.Change);
        var roots = await Sender.Send(new GetCollectionTreeQuery(), Token);
        if (mode == SubCollectionsOnDelete.MoveUp)
        {
            Assert.Equal([trips, italy], change.CollectionIds);
            var italyNode = Assert.Single(roots);
            Assert.Equal((italy, rome), (italyNode.Collection.Id, Assert.Single(italyNode.Children).Collection.Id));
            Assert.Equal(2, italyNode.TotalItemCount);
        }
        else
        {
            Assert.Equal([trips, italy, rome], change.CollectionIds);
            Assert.Empty(roots);
        }
    }

    private async Task<Id<Collection>> CreateAsync(string name, Id<Collection>? parentId = null, params Id<MediaItem>[] itemIds)
    {
        var result = await Sender.Send(new CreateCollectionCommand(name, itemIds, parentId), Token);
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
