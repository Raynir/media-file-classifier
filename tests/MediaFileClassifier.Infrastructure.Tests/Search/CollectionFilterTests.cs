using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

namespace MediaFileClassifier.Infrastructure.Tests.Search;

/// <summary>
/// The collection filter (E11-S02-T05, D700): items in any of the picked collections, combined with a search and other
/// filters, and a deleted or unreadable collection matching nothing.
/// </summary>
public sealed class CollectionFilterTests : IAsyncLifetime
{
    private SearchTestBed bed = null!;
    private CollectionFilter filter = null!;
    private List<MediaItem> items = [];
    private Id<Collection> wedding;
    private Id<Collection> archive;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        bed = await SearchTestBed.CreateAsync();
        filter = new CollectionFilter(bed.Session);
        items =
        [
            await bed.AddItemAsync(1, "sunset beach"),
            await bed.AddItemAsync(2, "sunset city"),
            await bed.AddItemAsync(3, "forest"),
            await bed.AddItemAsync(4, "sunset lake"),
        ];

        var collections = bed.Library.Library.Collections;
        var now = bed.Library.Clock.Tick();
        var weddingCollection = Collection.Create("Wedding", now);
        var archiveCollection = Collection.Create("Archive", now);
        await collections.AddAsync(weddingCollection, Token);
        await collections.AddAsync(archiveCollection, Token);
        await collections.AddAsync(Collection.Create("Empty", now), Token);
        wedding = weddingCollection.Id;
        archive = archiveCollection.Id;

        // Item 1 and 2 are in Wedding, 2 and 3 in Archive, 4 in none.
        await collections.AddMembershipsAsync(
            [new(wedding, items[0].Id), new(wedding, items[1].Id), new(archive, items[1].Id), new(archive, items[2].Id)],
            now,
            Token);
    }

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task OneCollection_KeepsItsItems()
    {
        var names = await SearchAsync(null, wedding.ToString());

        Assert.Equal([0, 1], names);
    }

    [Fact]
    public async Task SeveralCollections_MatchItemsInAnyOfThem_EachOnce()
    {
        var names = await SearchAsync(null, wedding.ToString(), archive.ToString());

        Assert.Equal([0, 1, 2], names);
    }

    [Fact]
    public async Task WithSearchText_BothMustMatch()
    {
        var names = await SearchAsync("sunset", archive.ToString());

        Assert.Equal([1], names);
    }

    [Fact]
    public async Task WithAnotherFilter_BothMustMatch()
    {
        items[0].SetFavorite(true, bed.Library.Clock.Tick());
        await bed.Library.Library.Items.UpdateAsync(items[0], Token);
        var query = new SearchQuery
        {
            Filter = new SearchFilter
            {
                Conditions =
                [
                    new FilterCondition(filter, new MultiSelectValue([wedding.ToString()])),
                    new FilterCondition(new FavoriteTestFilter(), new BooleanValue(true)),
                ],
            },
        };

        var results = await bed.SearchAsync(query);

        Assert.Equal([items[0].Id], results.Hits.Select(hit => hit.ItemId));
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000001")]
    public async Task ADeletedOrUnreadableCollection_MatchesNothing(string value)
    {
        var names = await SearchAsync(null, value);

        Assert.Empty(names);
    }

    [Fact]
    public async Task ADeletedCollection_NoLongerMatches_WhileTheOthersStillDo()
    {
        await bed.Library.Library.Collections.DeleteAsync(wedding, Token);

        var names = await SearchAsync(null, wedding.ToString(), archive.ToString());

        Assert.Equal([1, 2], names);
    }

    [Fact]
    public async Task Options_ListEveryCollectionAZ_WithItsCount_IncludingEmptyOnes()
    {
        var options = await filter.GetOptionsAsync(null, Token);

        Assert.Equal(["Archive", "Empty", "Wedding"], options.Select(option => option.DisplayName));
        Assert.Equal([2, 0, 2], options.Select(option => option.Count));
        Assert.Equal(archive.ToString(), options[0].Value);
        Assert.True(filter.ValuesAreEntities);
    }

    [Fact]
    public async Task WithSubCollections_ThePickedParentTakesItsDescendantsItems_AndWithoutOnlyItsOwn()
    {
        // Wedding has Rings (item 3) and Rings has Gold (item 4); item 1 is in Wedding itself.
        var collections = bed.Library.Library.Collections;
        var now = bed.Library.Clock.Tick();
        var rings = Collection.Create("Rings", wedding, now);
        var gold = Collection.Create("Gold", rings.Id, now);
        await collections.AddAsync(rings, Token);
        await collections.AddAsync(gold, Token);
        await collections.AddMembershipsAsync([new(rings.Id, items[2].Id), new(gold.Id, items[3].Id), new(gold.Id, items[2].Id)], now, Token);

        Assert.Equal<int[]>([0, 1, 2, 3], await SearchAsync(null, wedding + "+"));
        Assert.Equal<int[]>([0, 1], await SearchAsync(null, wedding.ToString()));
        Assert.Equal<int[]>([2, 3], await SearchAsync(null, rings.Id + "+"));

        // Mixed: one with its sub-collections, one on its own; any of them matches, each item once.
        Assert.Equal<int[]>([1, 2, 3], await SearchAsync(null, archive.ToString(), gold.Id + "+", rings.Id + "+"));
    }

    [Fact]
    public async Task Options_AreATree_ParentsFirstThenTheirChildren_WithDepthAndOwnCounts()
    {
        var collections = bed.Library.Library.Collections;
        var now = bed.Library.Clock.Tick();
        await collections.AddAsync(Collection.Create("Rings", wedding, now), Token);
        await collections.AddAsync(Collection.Create("Album", wedding, now), Token);

        var options = await filter.GetOptionsAsync(null, Token);

        Assert.Equal(["Archive", "Empty", "Wedding", "Album", "Rings"], options.Select(option => option.DisplayName));
        Assert.Equal([0, 0, 0, 1, 1], options.Select(option => option.Depth));
        Assert.Equal([false, false, true, false, false], options.Select(option => option.HasChildren));
        Assert.Equal(2, options[2].Count);
    }

    [Fact]
    public async Task Options_AreEmpty_WithoutALibrary()
    {
        var options = await new CollectionFilter(new TestSession(null)).GetOptionsAsync(null, Token);

        Assert.Empty(options);
    }

    [Fact]
    public void ToSql_PassesTheIdsAsParameters()
    {
        var sql = new Infrastructure.DataAccess.Search.SearchSql();

        var condition = filter.ToSql(new MultiSelectValue([wedding.ToString(), "junk"]), sql);

        Assert.NotNull(condition);
        Assert.DoesNotContain(wedding.ToString(), condition, StringComparison.Ordinal);
        Assert.Equal([wedding.ToString()], sql.Parameters.Select(parameter => parameter.Value));
    }

    private async Task<int[]> SearchAsync(string? text, params string[] collections)
    {
        var query = new SearchQuery
        {
            Text = text,
            Filter = new SearchFilter { Conditions = [new FilterCondition(filter, new MultiSelectValue(collections))] },
        };
        var results = await bed.SearchAsync(query);
        return [.. results.Hits.Select(hit => items.FindIndex(item => item.Id == hit.ItemId)).Order()];
    }
}
