using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests for the scoped item reads of <c>MediaItemRepository</c> that the navigation panel uses (E13-S02).
/// </summary>
public sealed class MediaItemFilterTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;
    private IndexedFolder other = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        bed = await LibraryTestBed.CreateAsync();
        other = IndexedFolder.Create(bed.Library.Library.Id, @"E:\Other", @"E:\Other", LibraryTestBed.Start);
        await bed.Library.Folders.AddAsync(other, Token);
        await bed.Library.Items.AddRangeAsync(
            [
                Item(bed.Folder, "top.jpg"),
                Item(bed.Folder, "2024/a.jpg"),
                Item(bed.Folder, "2024/trip/b.jpg"),
                Item(bed.Folder, "2024/trip/c.jpg"),
                Item(bed.Folder, "2024_x/d.jpg"),
                Item(bed.Folder, "100%/e.jpg"),
                Item(bed.Folder, "2024/excluded.jpg", MediaItemStatus.Excluded),
                Item(other, "2024/f.jpg"),
                Item(bed.Folder, "old/g.jpg", importedAt: LibraryTestBed.Start.AddDays(-30)),
            ],
            Token);
    }

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Theory]
    [InlineData(null, 8)]
    [InlineData("", 7)]
    [InlineData("2024", 3)]
    [InlineData("2024/trip", 2)]
    [InlineData("2024/trip/", 2)]
    [InlineData("100%", 1)]
    [InlineData("2024_x", 1)]
    [InlineData("missing", 0)]
    public async Task Subfolder_ShowsItsItemsAndTheOnesInside_ButNotExcludedOrLookalikes(string? subfolder, int expected)
    {
        var filter = subfolder is null ? MediaItemFilter.All : new MediaItemFilter { FolderId = bed.Folder.Id, Subfolder = subfolder };

        Assert.Equal(expected, await bed.Library.Items.CountAsync(filter, Token));
        Assert.Equal(expected, (await bed.Library.Items.GetSummariesAsync(filter, 0, 100, Token)).Count);
    }

    [Theory]
    [InlineData("Фото", 2)]
    [InlineData("фото", 2)]
    [InlineData("ФОТО/Ещё", 1)]
    [InlineData("фото/ещё", 1)]
    [InlineData("фот", 0)]
    public async Task Subfolder_IgnoresCaseInEveryAlphabet(string subfolder, int expected)
    {
        await bed.Library.Items.AddRangeAsync([Item(bed.Folder, "Фото/a.jpg"), Item(bed.Folder, "Фото/Ещё/b.jpg"), Item(bed.Folder, "Фотограф/c.jpg")], Token);
        var filter = new MediaItemFilter { FolderId = bed.Folder.Id, Subfolder = subfolder };

        Assert.Equal(expected, await bed.Library.Items.CountAsync(filter, Token));
        Assert.Equal(expected, (await bed.Library.Items.GetSummariesAsync(filter, 0, 100, Token)).Count);
    }

    [Fact]
    public async Task GetSubfoldersAsync_FindsTheChildrenOfAFolderTypedInAnotherCase()
    {
        await bed.Library.Items.AddRangeAsync([Item(bed.Folder, "Фото/Ещё/b.jpg"), Item(bed.Folder, "Фото/Ещё/c.jpg")], Token);

        var subfolders = await bed.Library.Items.GetSubfoldersAsync(bed.Folder.Id, "фото", Token);

        Assert.Equal(["Ещё:2"], subfolders.Select(folder => $"{folder.Name}:{folder.Count}"));
    }

    [Fact]
    public async Task ImportedSince_ShowsOnlyRecentItems()
    {
        var filter = new MediaItemFilter { ImportedSince = LibraryTestBed.Start.AddDays(-7) };

        var page = await bed.Library.Items.GetSummariesAsync(filter, 0, 100, Token);

        Assert.Equal(7, page.Count);
        Assert.DoesNotContain(page, item => item.FileName == "g.jpg");
    }

    [Fact]
    public async Task CountNewerAsync_CountsOnlyItemsTheFilterShows()
    {
        var filter = new MediaItemFilter { FolderId = bed.Folder.Id, Subfolder = "2024" };
        var page = await bed.Library.Items.GetSummariesAsync(filter, 0, 100, Token);

        for (var i = 0; i < page.Count; i++)
        {
            Assert.Equal(i, await bed.Library.Items.CountNewerAsync(filter, page[i].Id, Token));
        }
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 6)]
    [InlineData(null, 8)]
    public async Task IsFavorite_ShowsFavoritesOrTheRest_ButNeverExcludedItems(bool? favorite, int expected)
    {
        foreach (var path in new[] { "top.jpg", "2024/a.jpg", "2024/excluded.jpg" })
        {
            var item = await bed.Library.Items.FindByPathAsync(bed.Folder.Id, RelativePath.From(path), Token);
            item!.SetFavorite(true, LibraryTestBed.Start);
            await bed.Library.Items.UpdateAsync(item, Token);
        }

        var filter = new MediaItemFilter { IsFavorite = favorite };

        Assert.Equal(expected, await bed.Library.Items.CountAsync(filter, Token));
        Assert.Equal(expected, (await bed.Library.Items.GetSummariesAsync(filter, 0, 100, Token)).Count);
        Assert.All(
            await bed.Library.Items.GetSummariesAsync(new MediaItemFilter { IsFavorite = true }, 0, 100, Token),
            summary => Assert.True(summary.IsFavorite));
    }

    [Fact]
    public async Task CollectionId_ShowsTheMembers_MissingOnesIncluded_ButNotExcludedOrOtherCollections()
    {
        var wedding = Collection.Create("Wedding", LibraryTestBed.Start);
        var other = Collection.Create("Other", LibraryTestBed.Start);
        await bed.Library.Collections.AddAsync(wedding, Token);
        await bed.Library.Collections.AddAsync(other, Token);
        var missing = await bed.Library.Items.FindByPathAsync(bed.Folder.Id, RelativePath.From("2024/a.jpg"), Token);
        missing!.ChangeStatus(MediaItemStatus.Missing, LibraryTestBed.Start);
        await bed.Library.Items.UpdateAsync(missing, Token);
        var members = new List<Domain.Identity.Id<MediaItem>>();
        foreach (var path in new[] { "top.jpg", "2024/a.jpg", "2024/excluded.jpg" })
        {
            members.Add((await bed.Library.Items.FindByPathAsync(bed.Folder.Id, RelativePath.From(path), Token))!.Id);
        }

        await bed.Library.Collections.AddMembershipsAsync([.. members.Select(id => new MembershipKey(wedding.Id, id))], LibraryTestBed.Start, Token);
        await bed.Library.Collections.AddMembershipsAsync([new MembershipKey(other.Id, members[0])], LibraryTestBed.Start, Token);

        var filter = new MediaItemFilter { CollectionId = wedding.Id };

        Assert.Equal(2, await bed.Library.Items.CountAsync(filter, Token));
        var shown = await bed.Library.Items.GetSummariesAsync(filter, 0, 100, Token);
        Assert.Equal(new HashSet<Domain.Identity.Id<MediaItem>> { members[0], members[1] }, shown.Select(summary => summary.Id).ToHashSet());
    }

    [Fact]
    public async Task CollectionId_WithSubCollections_ShowsTheDescendantsItemsToo_EachOnce_AndOffShowsOnlyItsOwn()
    {
        var trips = Collection.Create("Trips", LibraryTestBed.Start);
        var italy = Collection.Create("Italy", trips.Id, LibraryTestBed.Start);
        var rome = Collection.Create("Rome", italy.Id, LibraryTestBed.Start);
        var other = Collection.Create("Other", LibraryTestBed.Start);
        foreach (var collection in new[] { trips, italy, rome, other })
        {
            await bed.Library.Collections.AddAsync(collection, Token);
        }

        var ids = new List<Domain.Identity.Id<MediaItem>>();
        foreach (var path in new[] { "top.jpg", "2024/a.jpg", "2024/trip/b.jpg", "old/g.jpg" })
        {
            ids.Add((await bed.Library.Items.FindByPathAsync(bed.Folder.Id, RelativePath.From(path), Token))!.Id);
        }

        // top: in Trips and Rome (once in the result); a: in Italy; b: in Rome two levels down; c: elsewhere only.
        await bed.Library.Collections.AddMembershipsAsync(
            [new(trips.Id, ids[0]), new(rome.Id, ids[0]), new(italy.Id, ids[1]), new(rome.Id, ids[2]), new(other.Id, ids[3])],
            LibraryTestBed.Start,
            Token);

        var with = new MediaItemFilter { CollectionId = trips.Id, IncludeSubCollections = true };
        var without = new MediaItemFilter { CollectionId = trips.Id };
        var leaf = new MediaItemFilter { CollectionId = rome.Id, IncludeSubCollections = true };

        Assert.Equal(3, await bed.Library.Items.CountAsync(with, Token));
        Assert.Equal(
            new HashSet<Domain.Identity.Id<MediaItem>> { ids[0], ids[1], ids[2] },
            (await bed.Library.Items.GetSummariesAsync(with, 0, 100, Token)).Select(summary => summary.Id).ToHashSet());
        Assert.Equal(1, await bed.Library.Items.CountAsync(without, Token));
        Assert.Equal(2, await bed.Library.Items.CountAsync(leaf, Token));
    }

    [Theory]
    [InlineData("", "100%:1,2024:3,2024_x:1,old:1")]
    [InlineData("2024", "trip:2")]
    [InlineData("2024/trip", "")]
    public async Task GetSubfoldersAsync_ListsTheNextLevelWithCounts(string subfolder, string expected)
    {
        var subfolders = await bed.Library.Items.GetSubfoldersAsync(bed.Folder.Id, subfolder, Token);

        Assert.Equal(expected, string.Join(',', subfolders.Select(folder => $"{folder.Name}:{folder.Count}")));
    }

    private static MediaItem Item(IndexedFolder folder, string path, MediaItemStatus status = MediaItemStatus.Pending, DateTimeOffset? importedAt = null)
    {
        var item = MediaItem.Discover(folder.Id, RelativePath.From(path), MediaType.Image, 1, LibraryTestBed.Start, LibraryTestBed.Start, null, importedAt ?? LibraryTestBed.Start);
        if (status != MediaItemStatus.Discovered)
        {
            item.ChangeStatus(status, LibraryTestBed.Start);
        }

        return item;
    }
}
