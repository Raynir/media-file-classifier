using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests for the collection tree in the repository (E11-S04-T01, and the delete modes of T04) against a real library:
/// recursive queries, moves with cycle and name checks, and deleting a parent without touching items.
/// </summary>
public sealed class CollectionTreeRepositoryTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ICollectionRepository Collections => bed.Library.Collections;

    private DateTimeOffset Now => bed.Clock.GetUtcNow();

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task Add_UnderAParent_IsItsChildAndIncludesSubCollections()
    {
        var trips = await AddAsync("Trips");

        var italy = await AddAsync("Italy", trips);

        var stored = await Collections.GetAsync(italy, Token);
        Assert.Equal(trips, stored?.ParentId);
        Assert.True(stored?.IncludeSubCollections);
        Assert.Equal([italy], (await Collections.GetChildrenAsync(trips, Token)).Select(collection => collection.Id));
        Assert.Equal([trips], (await Collections.GetChildrenAsync(null, Token)).Select(collection => collection.Id));
    }

    [Fact]
    public async Task Add_UnknownParent_ThrowsAndAddsNothing()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Collections.AddAsync(Collection.Create("Italy", Id<Collection>.New(), Now), Token));

        Assert.Empty(await Collections.GetAllAsync(Token));
    }

    [Fact]
    public async Task TreeQueries_FourLevels_FindDescendantsAndThePath()
    {
        var (trips, japan, tokyo, shibuya, other) = await BuildTreeAsync();

        Assert.Equal([japan, tokyo, shibuya], (await Collections.GetDescendantIdsAsync(trips, Token)).OrderBy(Order(trips, japan, tokyo, shibuya)));
        Assert.Equal([shibuya], await Collections.GetDescendantIdsAsync(tokyo, Token));
        Assert.Empty(await Collections.GetDescendantIdsAsync(shibuya, Token));
        Assert.Empty(await Collections.GetDescendantIdsAsync(Id<Collection>.New(), Token));
        Assert.Equal(["Trips", "Japan", "Tokyo", "Shibuya"], (await Collections.GetPathAsync(shibuya, Token)).Select(collection => collection.Name));
        Assert.Equal(["Other"], (await Collections.GetPathAsync(other, Token)).Select(collection => collection.Name));
        Assert.Empty(await Collections.GetPathAsync(Id<Collection>.New(), Token));
    }

    [Fact]
    public async Task TotalItemCounts_CountEachItemOnce_LeaveOutExcludedAndKeepMissing()
    {
        var (trips, japan, tokyo, _, other) = await BuildTreeAsync();
        var (shared, onlyTokyo, missing, excluded) = (await AddItemAsync(1), await AddItemAsync(2), await AddItemAsync(3, MediaItemStatus.Missing), await AddItemAsync(4));
        await Collections.AddMembershipsAsync(
            [Key(trips, shared), Key(japan, shared), Key(tokyo, shared), Key(tokyo, onlyTokyo), Key(japan, missing), Key(tokyo, excluded), Key(other, onlyTokyo)],
            Now,
            Token);
        await bed.Library.Items.ExcludeAsync([excluded], "test", Now, Token);

        var totals = await Collections.GetTotalItemCountsAsync(Token);

        Assert.Equal(3, totals[trips]);
        Assert.Equal(3, totals[japan]);
        Assert.Equal(2, totals[tokyo]);
        Assert.Equal(1, totals[other]);
        Assert.Equal(4, totals.Count);
    }

    [Fact]
    public async Task Memberships_WithOrWithoutSubCollections()
    {
        var (trips, japan, tokyo, _, other) = await BuildTreeAsync();
        var (first, second, third) = (await AddItemAsync(1), await AddItemAsync(2), await AddItemAsync(3));
        await Collections.AddMembershipsAsync([Key(trips, first), Key(japan, second), Key(tokyo, first), Key(other, third)], Now, Token);

        var own = await Collections.GetMembershipsAsync(trips, includeSubCollections: false, Token);
        var all = await Collections.GetMembershipsAsync(trips, includeSubCollections: true, Token);

        Assert.Equal([Key(trips, first)], own.Select(membership => Key(membership.CollectionId, membership.ItemId)));
        Assert.Equal(
            new HashSet<MembershipKey> { Key(trips, first), Key(japan, second), Key(tokyo, first) },
            all.Select(membership => Key(membership.CollectionId, membership.ItemId)).ToHashSet());
        Assert.Empty(await Collections.GetMembershipsAsync(Id<Collection>.New(), includeSubCollections: true, Token));
    }

    [Fact]
    public async Task Move_IntoAnotherCollection_ChangesOnlyTheParentAndRaisesChanged()
    {
        var (trips, _, tokyo, shibuya, other) = await BuildTreeAsync();
        var item = await AddItemAsync(1);
        await Collections.AddMembershipsAsync([Key(tokyo, item)], Now, Token);
        var changed = 0;
        Collections.Changed += (_, _) => changed++;

        Assert.Equal(CollectionMoveOutcome.Moved, await Collections.MoveAsync(tokyo, other, Token));

        Assert.Equal(1, changed);
        Assert.Equal(["Other", "Tokyo", "Shibuya"], (await Collections.GetPathAsync(shibuya, Token)).Select(collection => collection.Name));
        Assert.Equal([tokyo, shibuya], (await Collections.GetDescendantIdsAsync(other, Token)).OrderBy(Order(tokyo, shibuya)));
        Assert.DoesNotContain(tokyo, await Collections.GetDescendantIdsAsync(trips, Token));
        Assert.Equal(tokyo, Assert.Single(await Collections.GetMembershipsAsync([item], Token)).CollectionId);
    }

    [Fact]
    public async Task Move_ToTheTopLevel_HasNoParent()
    {
        var (_, _, tokyo, _, _) = await BuildTreeAsync();

        Assert.Equal(CollectionMoveOutcome.Moved, await Collections.MoveAsync(tokyo, null, Token));

        Assert.Null((await Collections.GetAsync(tokyo, Token))?.ParentId);
        Assert.Contains(tokyo, (await Collections.GetChildrenAsync(null, Token)).Select(collection => collection.Id));
    }

    [Fact]
    public async Task Move_IntoItselfOrADescendant_IsACycleAndChangesNothing()
    {
        var (trips, japan, tokyo, shibuya, _) = await BuildTreeAsync();
        var changed = 0;
        Collections.Changed += (_, _) => changed++;

        Assert.Equal(CollectionMoveOutcome.Cycle, await Collections.MoveAsync(trips, trips, Token));
        Assert.Equal(CollectionMoveOutcome.Cycle, await Collections.MoveAsync(trips, japan, Token));
        Assert.Equal(CollectionMoveOutcome.Cycle, await Collections.MoveAsync(trips, shibuya, Token));
        Assert.Equal(CollectionMoveOutcome.Cycle, await Collections.MoveAsync(japan, shibuya, Token));

        Assert.Equal(0, changed);
        Assert.Null((await Collections.GetAsync(trips, Token))?.ParentId);
        Assert.Equal(["Trips", "Japan", "Tokyo", "Shibuya"], (await Collections.GetPathAsync(shibuya, Token)).Select(collection => collection.Name));
        Assert.Equal(trips, (await Collections.GetAsync(japan, Token))?.ParentId);
        Assert.Equal(japan, (await Collections.GetAsync(tokyo, Token))?.ParentId);
    }

    [Fact]
    public async Task Move_UpTheBranch_IsAllowed()
    {
        var (trips, _, _, shibuya, _) = await BuildTreeAsync();

        Assert.Equal(CollectionMoveOutcome.Moved, await Collections.MoveAsync(shibuya, trips, Token));

        Assert.Equal(["Trips", "Shibuya"], (await Collections.GetPathAsync(shibuya, Token)).Select(collection => collection.Name));
    }

    [Fact]
    public async Task Move_NameTakenAtTheTarget_IgnoringCase_ChangesNothing()
    {
        var (trips, japan, _, _, other) = await BuildTreeAsync();
        await AddAsync("JAPAN", other);

        Assert.Equal(CollectionMoveOutcome.NameTaken, await Collections.MoveAsync(japan, other, Token));
        Assert.Equal(trips, (await Collections.GetAsync(japan, Token))?.ParentId);
    }

    [Fact]
    public async Task Move_SameParentOrUnknown_ReportsWhyAndChangesNothing()
    {
        var (trips, japan, _, _, _) = await BuildTreeAsync();
        var changed = 0;
        Collections.Changed += (_, _) => changed++;

        Assert.Equal(CollectionMoveOutcome.Unchanged, await Collections.MoveAsync(japan, trips, Token));
        Assert.Equal(CollectionMoveOutcome.Unchanged, await Collections.MoveAsync(trips, null, Token));
        Assert.Equal(CollectionMoveOutcome.NotFound, await Collections.MoveAsync(Id<Collection>.New(), trips, Token));
        Assert.Equal(CollectionMoveOutcome.ParentNotFound, await Collections.MoveAsync(japan, Id<Collection>.New(), Token));

        Assert.Equal(0, changed);
        Assert.Equal(trips, (await Collections.GetAsync(japan, Token))?.ParentId);
    }

    [Fact]
    public async Task IncludeSubCollections_IsStoredAndListed()
    {
        var trips = await AddAsync("Trips");

        Assert.True(await Collections.SetIncludeSubCollectionsAsync(trips, false, Token));
        await bed.ReopenAsync();

        Assert.False((await Collections.GetAsync(trips, Token))?.IncludeSubCollections);
        Assert.False(Assert.Single(await Collections.GetAllAsync(Token)).IncludeSubCollections);
        Assert.False(await Collections.SetIncludeSubCollectionsAsync(Id<Collection>.New(), true, Token));
    }

    [Fact]
    public async Task DeleteMovingUp_ChildrenJoinTheGrandparent_TakenNamesGetANumber()
    {
        var (trips, japan, tokyo, shibuya, _) = await BuildTreeAsync();
        var kyoto = await AddAsync("Kyoto", japan);
        await AddAsync("kyoto", trips);
        var (inJapan, inTokyo) = (await AddItemAsync(1), await AddItemAsync(2));
        await Collections.AddMembershipsAsync([Key(japan, inJapan), Key(tokyo, inTokyo), Key(trips, inJapan)], Now, Token);

        var result = await Collections.DeleteAsync(japan, SubCollectionsOnDelete.MoveUp, Token);

        Assert.Equal([japan], result.DeletedIds);
        Assert.Equal(new HashSet<Id<Collection>> { tokyo, kyoto }, result.MovedIds.ToHashSet());
        Assert.Equal(new CollectionRename(kyoto, "Kyoto", "Kyoto (2)"), Assert.Single(result.Renamed));
        Assert.Null(await Collections.GetAsync(japan, Token));
        Assert.Equal(["Trips", "Tokyo", "Shibuya"], (await Collections.GetPathAsync(shibuya, Token)).Select(collection => collection.Name));
        Assert.Equal(trips, (await Collections.GetAsync(kyoto, Token))?.ParentId);
        Assert.Equal("Kyoto (2)", (await Collections.GetAsync(kyoto, Token))?.Name);
        await AssertItemsKeptAsync(inJapan, inTokyo);
        Assert.Equal([trips], (await Collections.GetMembershipsAsync([inJapan], Token)).Select(membership => membership.CollectionId));
        Assert.Equal([tokyo], (await Collections.GetMembershipsAsync([inTokyo], Token)).Select(membership => membership.CollectionId));
    }

    [Fact]
    public async Task DeleteMovingUp_TopLevelParent_ChildrenBecomeTopLevel_AndMayTakeItsName()
    {
        var trips = await AddAsync("Trips");
        var inner = await AddAsync("trips", trips);
        var italy = await AddAsync("Italy", trips);
        await AddAsync("Italy");
        await AddAsync("Italy (2)");

        var result = await Collections.DeleteAsync(trips, SubCollectionsOnDelete.MoveUp, Token);

        Assert.True(result.Deleted);
        Assert.Equal(new CollectionRename(italy, "Italy", "Italy (3)"), Assert.Single(result.Renamed));
        var top = (await Collections.GetChildrenAsync(null, Token)).ToDictionary(collection => collection.Id, collection => collection.Name);
        Assert.Equal("trips", top[inner]);
        Assert.Equal("Italy (3)", top[italy]);
        Assert.Equal(4, top.Count);
    }

    [Fact]
    public async Task DeleteWithSubCollections_RemovesTheWholeBranch_ButNoItems()
    {
        var (trips, japan, tokyo, shibuya, other) = await BuildTreeAsync();
        var (first, second, third) = (await AddItemAsync(1), await AddItemAsync(2), await AddItemAsync(3));
        await Collections.AddMembershipsAsync([Key(japan, first), Key(tokyo, second), Key(shibuya, third), Key(other, second)], Now, Token);
        var changed = 0;
        Collections.Changed += (_, _) => changed++;

        var result = await Collections.DeleteAsync(japan, SubCollectionsOnDelete.Delete, Token);

        Assert.Equal([japan, tokyo, shibuya], result.DeletedIds);
        Assert.Empty(result.MovedIds);
        Assert.Equal(1, changed);
        Assert.Equal(new HashSet<Id<Collection>> { trips, other }, (await Collections.GetAllAsync(Token)).Select(collection => collection.Id).ToHashSet());
        await AssertItemsKeptAsync(first, second, third);
        Assert.Equal([other], (await Collections.GetMembershipsAsync([first, second, third], Token)).Select(membership => membership.CollectionId));
    }

    [Theory]
    [InlineData(SubCollectionsOnDelete.MoveUp)]
    [InlineData(SubCollectionsOnDelete.Delete)]
    public async Task Delete_LeafOrUnknown_DeletesJustItOrNothing(SubCollectionsOnDelete mode)
    {
        var (_, _, _, shibuya, _) = await BuildTreeAsync();

        Assert.Equal([shibuya], (await Collections.DeleteAsync(shibuya, mode, Token)).DeletedIds);
        Assert.False((await Collections.DeleteAsync(Id<Collection>.New(), mode, Token)).Deleted);
        Assert.Equal(4, (await Collections.GetAllAsync(Token)).Count);
    }

    [Fact]
    public async Task DeleteWithoutMode_StillRefusesAParent()
    {
        var (trips, _, _, _, _) = await BuildTreeAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Collections.DeleteAsync(trips, Token));
    }

    private static MembershipKey Key(Id<Collection> collectionId, Id<MediaItem> itemId) => new(collectionId, itemId);

    private static Func<Id<Collection>, int> Order(params Id<Collection>[] ids) => id => Array.IndexOf(ids, id);

    /// <summary>
    /// Builds Trips / Japan / Tokyo / Shibuya and a top-level Other.
    /// </summary>
    private async Task<(Id<Collection> Trips, Id<Collection> Japan, Id<Collection> Tokyo, Id<Collection> Shibuya, Id<Collection> Other)> BuildTreeAsync()
    {
        var trips = await AddAsync("Trips");
        var japan = await AddAsync("Japan", trips);
        var tokyo = await AddAsync("Tokyo", japan);
        var shibuya = await AddAsync("Shibuya", tokyo);
        var other = await AddAsync("Other");
        return (trips, japan, tokyo, shibuya, other);
    }

    private async Task<Id<Collection>> AddAsync(string name, Id<Collection>? parentId = null)
    {
        var collection = Collection.Create(name, parentId, Now);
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

    private async Task AssertItemsKeptAsync(params Id<MediaItem>[] itemIds)
    {
        foreach (var itemId in itemIds)
        {
            Assert.NotNull(await bed.Library.Items.GetAsync(itemId, Token));
        }
    }
}
