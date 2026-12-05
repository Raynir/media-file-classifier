using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests for the collection repository (E11-S02-T01) against a real library: names, memberships, counts, deletion and
/// the reserved parent and cover columns.
/// </summary>
public sealed class CollectionRepositoryTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ICollectionRepository Collections => bed.Library.Collections;

    private DateTimeOffset Now => bed.Clock.GetUtcNow();

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task Add_NewName_IsStoredAndRaisesChanged()
    {
        var changed = 0;
        Collections.Changed += (_, _) => changed++;
        var collection = Collection.Create("  Wedding ", Now);

        Assert.True(await Collections.AddAsync(collection, Token));

        var stored = await Collections.GetAsync(collection.Id, Token);
        Assert.Equal("Wedding", stored?.Name);
        Assert.Null(stored?.ParentId);
        Assert.Null(stored?.CoverItemId);
        Assert.Equal(1, changed);
    }

    [Theory]
    [InlineData("wedding")]
    [InlineData("WEDDING ")]
    public async Task Add_NameOfASiblingIgnoringCase_IsRefused(string name)
    {
        await Collections.AddAsync(Collection.Create("Wedding", Now), Token);

        Assert.False(await Collections.AddAsync(Collection.Create(name, Now), Token));

        Assert.Single(await Collections.GetAllAsync(Token));
    }

    [Fact]
    public async Task Add_NonAsciiNameDifferingInCase_IsRefused()
    {
        await Collections.AddAsync(Collection.Create("Ёлка", Now), Token);

        Assert.False(await Collections.AddAsync(Collection.Create("ёЛКА", Now), Token));
    }

    [Fact]
    public async Task Add_NameUsedUnderAnotherParent_IsAllowed()
    {
        var trips = Collection.Create("Trips", Now);
        await Collections.AddAsync(trips, Token);
        await Collections.AddAsync(new Collection(Id<Collection>.New(), "Italy", trips.Id, Now), Token);

        Assert.True(await Collections.AddAsync(Collection.Create("Italy", Now), Token));
    }

    [Fact]
    public async Task Rename_FreeName_RenamesAndCaseOnlyChangeIsAllowed()
    {
        var collection = Collection.Create("wedding", Now);
        await Collections.AddAsync(collection, Token);

        Assert.Equal(CollectionRenameOutcome.Renamed, await Collections.RenameAsync(collection.Id, "Wedding", Token));
        Assert.Equal("Wedding", (await Collections.GetAsync(collection.Id, Token))?.Name);
    }

    [Fact]
    public async Task Rename_ToASiblingsName_IsRefusedAndKeepsTheName()
    {
        var wedding = Collection.Create("Wedding", Now);
        await Collections.AddAsync(wedding, Token);
        await Collections.AddAsync(Collection.Create("Wallpapers", Now), Token);

        Assert.Equal(CollectionRenameOutcome.NameTaken, await Collections.RenameAsync(wedding.Id, "wallpapers", Token));
        Assert.Equal("Wedding", (await Collections.GetAsync(wedding.Id, Token))?.Name);
    }

    [Fact]
    public async Task Rename_UnknownCollection_IsNotFound() =>
        Assert.Equal(CollectionRenameOutcome.NotFound, await Collections.RenameAsync(Id<Collection>.New(), "Any", Token));

    [Fact]
    public async Task AddMemberships_AppendsInOrderAndSkipsExistingUnknownAndDuplicatePairs()
    {
        var collection = await AddCollectionAsync("Wedding");
        var (first, second, third) = (await AddItemAsync(1), await AddItemAsync(2), await AddItemAsync(3));
        await Collections.AddMembershipsAsync([Key(collection, first)], Now, Token);

        var added = await Collections.AddMembershipsAsync(
            [Key(collection, third), Key(collection, first), Key(collection, Id<MediaItem>.New()), Key(Id<Collection>.New(), second), Key(collection, second), Key(collection, third)],
            Now,
            Token);

        Assert.Equal([(third, ManualOrder.Step), (second, 2 * ManualOrder.Step)], added.Select(membership => (membership.ItemId, membership.Position)));
        var stored = await Collections.GetMembershipsAsync([first, second, third], Token);
        Assert.Equal([first, third, second], stored.OrderBy(membership => membership.Position).Select(membership => membership.ItemId));
    }

    [Fact]
    public async Task MoveInOrder_PlacesTheBlockBeforeTheTarget_WritesOnlyTheMovedItems_AndUndoRestoresTheOrder()
    {
        var collection = await AddCollectionAsync("Wedding");
        List<Id<MediaItem>> ids = [];
        for (var n = 1; n <= 5; n++)
        {
            ids.Add(await AddItemAsync(n));
        }

        await Collections.AddMembershipsAsync([.. ids.Select(id => Key(collection, id))], Now, Token);
        var before = (await Collections.GetMembershipsAsync(ids, Token)).ToDictionary(membership => membership.ItemId, membership => membership.Position);
        var changes = 0;
        Collections.Changed += (_, _) => changes++;

        var previous = await Collections.MoveInOrderAsync(collection, [ids[3], ids[1]], ids[4], Token);

        Assert.Equal(ids, previous);
        var after = (await Collections.GetMembershipsAsync(ids, Token)).ToDictionary(membership => membership.ItemId, membership => membership.Position);
        Assert.Equal([ids[0], ids[2], ids[1], ids[3], ids[4]], after.OrderBy(pair => pair.Value).Select(pair => pair.Key));

        // Only the two moved items were written: the others keep their positions.
        Assert.All(new[] { ids[0], ids[2], ids[4] }, id => Assert.Equal(before[id], after[id]));
        Assert.Equal(1, changes);

        Assert.True(await Collections.SetOrderAsync(collection, previous!, Token));
        var restored = (await Collections.GetMembershipsAsync(ids, Token)).OrderBy(membership => membership.Position).Select(membership => membership.ItemId);
        Assert.Equal(ids, restored);
    }

    [Fact]
    public async Task MoveInOrder_ToWhereTheyAre_ChangesNothingAndRaisesNoChange()
    {
        var collection = await AddCollectionAsync("Wedding");
        var (first, second) = (await AddItemAsync(1), await AddItemAsync(2));
        await Collections.AddMembershipsAsync([Key(collection, first), Key(collection, second)], Now, Token);
        var changed = 0;
        Collections.Changed += (_, _) => changed++;

        Assert.Null(await Collections.MoveInOrderAsync(collection, [second], before: null, Token));
        Assert.Null(await Collections.MoveInOrderAsync(Id<Collection>.New(), [first], second, Token));

        Assert.Equal(0, changed);
    }

    [Fact]
    public async Task MoveInOrder_RepeatedBlockDropsInALargeCollection_KeepTheOrder_AcrossRenumbering()
    {
        var collection = await AddCollectionAsync("Big");
        List<Id<MediaItem>> ids = [];
        for (var n = 1; n <= 300; n++)
        {
            ids.Add(await AddItemAsync(n));
        }

        await Collections.AddMembershipsAsync([.. ids.Select(id => Key(collection, id))], Now, Token);

        // Dropping the last ten in the middle again and again squeezes the gap until the collection is numbered afresh.
        var expected = new List<Id<MediaItem>>(ids);
        for (var round = 0; round < 12; round++)
        {
            var block = expected.TakeLast(10).ToList();
            var target = expected[150];
            Assert.NotNull(await Collections.MoveInOrderAsync(collection, block, target, Token));
            expected.RemoveRange(expected.Count - 10, 10);
            expected.InsertRange(expected.IndexOf(target), block);
        }

        var stored = (await Collections.GetMembershipsAsync(ids, Token)).OrderBy(membership => membership.Position).Select(membership => membership.ItemId);
        Assert.Equal(expected, stored);
    }

    [Fact]
    public async Task AddMemberships_AllPresent_ChangesNothingAndRaisesNoChange()
    {
        var collection = await AddCollectionAsync("Wedding");
        var item = await AddItemAsync(1);
        await Collections.AddMembershipsAsync([Key(collection, item)], Now, Token);
        var changed = 0;
        Collections.Changed += (_, _) => changed++;

        Assert.Empty(await Collections.AddMembershipsAsync([Key(collection, item)], bed.Clock.Tick(), Token));

        Assert.Equal(LibraryTestBed.Start, Assert.Single(await Collections.GetMembershipsAsync([item], Token)).AddedAt);
        Assert.Equal(0, changed);
    }

    [Fact]
    public async Task AddMemberships_ItemInSeveralCollections_BelongsToEach()
    {
        var (wedding, wallpapers) = (await AddCollectionAsync("Wedding"), await AddCollectionAsync("Wallpapers"));
        var item = await AddItemAsync(1);

        await Collections.AddMembershipsAsync([Key(wedding, item), Key(wallpapers, item)], Now, Token);

        Assert.Equal(
            new[] { wedding, wallpapers }.ToHashSet(),
            (await Collections.GetMembershipsAsync([item], Token)).Select(membership => membership.CollectionId).ToHashSet());
    }

    [Fact]
    public async Task RemoveMemberships_RemovesOnlyMembersAndKeepsTheItems()
    {
        var (wedding, wallpapers) = (await AddCollectionAsync("Wedding"), await AddCollectionAsync("Wallpapers"));
        var (first, second) = (await AddItemAsync(1), await AddItemAsync(2));
        await Collections.AddMembershipsAsync([Key(wedding, first), Key(wedding, second), Key(wallpapers, first)], Now, Token);

        var removed = await Collections.RemoveMembershipsAsync([Key(wedding, first), Key(wallpapers, second), Key(wedding, first)], Token);

        Assert.Equal([Key(wedding, first)], removed);
        Assert.Empty(await Collections.RemoveMembershipsAsync([Key(wedding, first)], Token));
        Assert.Equal(
            new[] { Key(wedding, second), Key(wallpapers, first) }.ToHashSet(),
            (await Collections.GetMembershipsAsync([first, second], Token)).Select(membership => Key(membership.CollectionId, membership.ItemId)).ToHashSet());
        Assert.Equal(2, (await bed.Library.Items.GetSummariesByIdsAsync([first, second], Token)).Count);
    }

    [Fact]
    public async Task Delete_RemovesTheCollectionAndItsMembershipsButNoItemsOrOtherMemberships()
    {
        var (wedding, wallpapers) = (await AddCollectionAsync("Wedding"), await AddCollectionAsync("Wallpapers"));
        var item = await AddItemAsync(1);
        await Collections.AddMembershipsAsync([Key(wedding, item), Key(wallpapers, item)], Now, Token);

        Assert.True(await Collections.DeleteAsync(wedding, Token));

        Assert.Null(await Collections.GetAsync(wedding, Token));
        Assert.Equal(wallpapers, Assert.Single(await Collections.GetMembershipsAsync([item], Token)).CollectionId);
        var summary = Assert.Single(await bed.Library.Items.GetSummariesByIdsAsync([item], Token));
        Assert.Equal(MediaItemStatus.Discovered, summary.Status);
        Assert.False(await Collections.DeleteAsync(wedding, Token));
    }

    [Fact]
    public async Task Delete_ParentOfAnotherCollection_IsRefusedUntilNestingDecides()
    {
        var trips = await AddCollectionAsync("Trips");
        await Collections.AddAsync(new Collection(Id<Collection>.New(), "Italy", trips, Now), Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Collections.DeleteAsync(trips, Token));

        Assert.NotNull(await Collections.GetAsync(trips, Token));
    }

    [Fact]
    public async Task GetAll_CountsMissingButNotExcludedItems_AndLastUseIsTheLatestAdd()
    {
        var wedding = await AddCollectionAsync("Wedding");
        var empty = await AddCollectionAsync("Empty");
        var (present, missing, excluded) = (await AddItemAsync(1), await AddItemAsync(2, MediaItemStatus.Missing), await AddItemAsync(3));
        await Collections.AddMembershipsAsync([Key(wedding, present), Key(wedding, missing), Key(wedding, excluded)], bed.Clock.Tick(), Token);
        await bed.Library.Items.ExcludeAsync([excluded], "test", Now, Token);

        var all = (await Collections.GetAllAsync(Token)).ToDictionary(collection => collection.Id);

        Assert.Equal(2, all[wedding].ItemCount);
        Assert.Equal(LibraryTestBed.Start.AddSeconds(1), all[wedding].LastUsedAt);
        Assert.Equal(0, all[empty].ItemCount);
        Assert.Equal(LibraryTestBed.Start, all[empty].LastUsedAt);
        Assert.Equal(3, (await Collections.GetMembershipsAsync([present, missing, excluded], Token)).Count);
    }

    [Fact]
    public async Task ForgettingAnItem_DeletesItsMembershipsAndClearsTheCover()
    {
        var item = await AddItemAsync(1);
        var collection = new Collection(Id<Collection>.New(), "Wedding", null, Now, item);
        await Collections.AddAsync(collection, Token);
        await Collections.AddMembershipsAsync([Key(collection.Id, item)], Now, Token);
        Assert.Equal(item, (await Collections.GetAsync(collection.Id, Token))?.CoverItemId);

        Assert.True(await bed.Library.Items.DeleteAsync(item, Token));

        Assert.Null((await Collections.GetAsync(collection.Id, Token))?.CoverItemId);
        Assert.Empty(await Collections.GetMembershipsAsync([item], Token));
    }

    [Fact]
    public async Task Memberships_SurviveReopening()
    {
        var collection = await AddCollectionAsync("Wedding");
        var item = await AddItemAsync(1);
        await Collections.AddMembershipsAsync([Key(collection, item)], Now, Token);

        await bed.ReopenAsync();

        var membership = Assert.Single(await Collections.GetMembershipsAsync([item], Token));
        Assert.Equal((collection, 0L, LibraryTestBed.Start), (membership.CollectionId, membership.Position, membership.AddedAt));
    }

    private static MembershipKey Key(Id<Collection> collectionId, Id<MediaItem> itemId) => new(collectionId, itemId);

    private async Task<Id<Collection>> AddCollectionAsync(string name)
    {
        var collection = Collection.Create(name, Now);
        Assert.True(await Collections.AddAsync(collection, Token));
        return collection.Id;
    }

    private async Task<Id<MediaItem>> AddItemAsync(int number, MediaItemStatus? status = null)
    {
        var item = bed.NewItem(number);
        if (status is { } value)
        {
            item.ChangeStatus(value, Now);
        }

        await bed.Library.Items.AddAsync(item, Token);
        return item.Id;
    }
}
