using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests for the collection cover (E11-S03-T03) against a real library: the default cover is the first item in manual
/// order, a pinned item wins until it leaves, a custom image wins over both, and the choices persist.
/// </summary>
public sealed class CollectionCoverRepositoryTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ICollectionRepository Collections => bed.Library.Collections;

    private DateTimeOffset Now => bed.Clock.GetUtcNow();

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task GetCovers_NothingChosen_IsTheFirstItemInManualOrder_AndFollowsReordering()
    {
        var (collection, items) = await AddCollectionWithItemsAsync(3);

        var covers = await Collections.GetCoversAsync(Token);
        Assert.Equal(items[0], covers[collection].ItemId);
        Assert.False(covers[collection].IsPinned);
        Assert.Null(covers[collection].CustomFile);

        await Collections.MoveInOrderAsync(collection, [items[2]], items[0], Token);

        Assert.Equal(items[2], (await Collections.GetCoversAsync(Token))[collection].ItemId);
    }

    [Fact]
    public async Task GetCovers_EmptyCollection_IsNotListed()
    {
        var empty = Collection.Create("Empty", Now);
        await Collections.AddAsync(empty, Token);

        Assert.DoesNotContain(empty.Id, (await Collections.GetCoversAsync(Token)).Keys);
    }

    [Fact]
    public async Task GetCovers_ExcludedFirstItem_IsSkipped()
    {
        var (collection, items) = await AddCollectionWithItemsAsync(2);
        await bed.Library.Items.ExcludeAsync([items[0]], "test", Now, Token);

        Assert.Equal(items[1], (await Collections.GetCoversAsync(Token))[collection].ItemId);
    }

    [Fact]
    public async Task SetCoverItem_PinsIt_AcrossReordering_AndPersists()
    {
        var (collection, items) = await AddCollectionWithItemsAsync(3);

        Assert.True(await Collections.SetCoverItemAsync(collection, items[1], Token));
        await Collections.MoveInOrderAsync(collection, [items[2]], items[0], Token);

        var cover = (await Collections.GetCoversAsync(Token))[collection];
        Assert.Equal(items[1], cover.ItemId);
        Assert.True(cover.IsPinned);
        Assert.Equal(items[1], (await Collections.GetAsync(collection, Token))?.CoverItemId);
    }

    [Fact]
    public async Task SetCoverItem_ItemNotInTheCollection_ChangesNothing()
    {
        var (collection, _) = await AddCollectionWithItemsAsync(1);
        var stranger = bed.NewItem(99);
        await bed.Library.Items.AddAsync(stranger, Token);

        Assert.False(await Collections.SetCoverItemAsync(collection, stranger.Id, Token));
        Assert.False(await Collections.SetCoverItemAsync(Id<Collection>.New(), stranger.Id, Token));
        Assert.Null((await Collections.GetAsync(collection, Token))?.CoverItemId);
    }

    [Fact]
    public async Task RemovingThePinnedItem_ReturnsTheCoverToTheDefault()
    {
        var (collection, items) = await AddCollectionWithItemsAsync(3);
        await Collections.SetCoverItemAsync(collection, items[2], Token);

        await Collections.RemoveMembershipsAsync([new MembershipKey(collection, items[2])], Token);

        var cover = (await Collections.GetCoversAsync(Token))[collection];
        Assert.Equal(items[0], cover.ItemId);
        Assert.False(cover.IsPinned);
        Assert.Null((await Collections.GetAsync(collection, Token))?.CoverItemId);

        // Adding it back doesn't pin it again.
        await Collections.AddMembershipsAsync([new MembershipKey(collection, items[2])], Now, Token);
        Assert.False((await Collections.GetCoversAsync(Token))[collection].IsPinned);
    }

    [Fact]
    public async Task SetCoverFile_ReplacesAPinnedItem_AndAnItemReplacesTheFile()
    {
        var (collection, items) = await AddCollectionWithItemsAsync(2);
        await Collections.SetCoverItemAsync(collection, items[1], Token);

        Assert.True(await Collections.SetCoverFileAsync(collection, "a.webp", Token));

        var cover = (await Collections.GetCoversAsync(Token))[collection];
        Assert.Equal("a.webp", cover.CustomFile);

        // The first item stays listed as the fallback for when the file is missing (e.g. after a restored backup), not the old pin.
        Assert.Equal(items[0], cover.ItemId);
        Assert.False(cover.IsPinned);
        var stored = await Collections.GetAsync(collection, Token);
        Assert.Null(stored?.CoverItemId);
        Assert.Equal("a.webp", stored?.CoverFile);
        Assert.Equal(new HashSet<string> { "a.webp" }, await Collections.GetCoverFilesAsync(Token));

        await Collections.SetCoverItemAsync(collection, items[1], Token);

        Assert.Null((await Collections.GetAsync(collection, Token))?.CoverFile);
        Assert.Empty(await Collections.GetCoverFilesAsync(Token));
    }

    [Fact]
    public async Task SetCoverFile_ForAnEmptyCollection_IsListed()
    {
        var empty = Collection.Create("Empty", Now);
        await Collections.AddAsync(empty, Token);

        Assert.True(await Collections.SetCoverFileAsync(empty.Id, "a.webp", Token));

        Assert.Equal("a.webp", (await Collections.GetCoversAsync(Token))[empty.Id].CustomFile);
        Assert.False(await Collections.SetCoverFileAsync(Id<Collection>.New(), "b.webp", Token));
    }

    [Fact]
    public async Task ResetCover_GoesBackToTheFirstItem_AndClearsBothChoices()
    {
        var (collection, items) = await AddCollectionWithItemsAsync(2);
        await Collections.SetCoverFileAsync(collection, "a.webp", Token);

        Assert.True(await Collections.ResetCoverAsync(collection, Token));

        Assert.Equal(items[0], (await Collections.GetCoversAsync(Token))[collection].ItemId);
        Assert.Empty(await Collections.GetCoverFilesAsync(Token));
        Assert.False(await Collections.ResetCoverAsync(Id<Collection>.New(), Token));
    }

    [Fact]
    public async Task CoverChanges_RaiseChanged()
    {
        var (collection, items) = await AddCollectionWithItemsAsync(1);
        var changed = 0;
        Collections.Changed += (_, _) => changed++;

        await Collections.SetCoverItemAsync(collection, items[0], Token);
        await Collections.SetCoverFileAsync(collection, "a.webp", Token);
        await Collections.ResetCoverAsync(collection, Token);

        Assert.Equal(3, changed);
    }

    private async Task<(Id<Collection> Collection, List<Id<MediaItem>> Items)> AddCollectionWithItemsAsync(int count)
    {
        var collection = Collection.Create("Wedding", Now);
        await Collections.AddAsync(collection, Token);
        List<Id<MediaItem>> items = [];
        for (var number = 1; number <= count; number++)
        {
            var item = bed.NewItem(number);
            await bed.Library.Items.AddAsync(item, Token);
            items.Add(item.Id);
            await Collections.AddMembershipsAsync([new MembershipKey(collection.Id, item.Id)], bed.Clock.Tick(), Token);
        }

        return (collection.Id, items);
    }
}
