using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Search;

public sealed class ItemListFilterTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ASearchShowsOnlyTheListedItems()
    {
        await using var bed = await SearchTestBed.CreateAsync();
        List<Id<MediaItem>> ids = [];
        for (var i = 0; i < 3; i++)
        {
            var now = bed.Library.Clock.Tick();
            var item = MediaItem.Discover(bed.Library.Folder.Id, RelativePath.From($"{i}.jpg"), MediaType.Image, 1000, now, now, (UInt128)(i + 1), now);
            item.ChangeStatus(MediaItemStatus.Pending, now);
            item.ChangeStatus(MediaItemStatus.Indexed, now);
            await bed.Library.Library.Items.AddAsync(item, Token);
            ids.Add(item.Id);
        }

        var registry = new FilterRegistry([new ItemListFilter()]);
        var state = FilterState.Empty.Set(ItemListValue.FilterId, new ItemListValue([ids[0], ids[2]], "Event: doesn't fit Number"));

        var results = await bed.SearchAsync(new() { Filter = state.ApplyTo(SearchFilter.None, registry) });

        Assert.Equal(new[] { ids[0], ids[2] }.OrderBy(id => id.Value), results.Hits.Select(hit => hit.ItemId).OrderBy(id => id.Value));
    }

    [Fact]
    public void TheListIsNeverSaved()
    {
        var registry = new FilterRegistry([new ItemListFilter()]);
        var state = FilterState.Empty.Set(ItemListValue.FilterId, new ItemListValue([Id<MediaItem>.New()], "Event: doesn't fit Number"));

        var read = new FilterStateSerializer(registry, NullLogger<FilterStateSerializer>.Instance).Deserialize(FilterStateSerializer.Serialize(state));

        Assert.True(read.IsEmpty);
    }

    [Fact]
    public void TheListAloneIsNothingToSaveAsASearch()
    {
        var state = FilterState.Empty.Set(ItemListValue.FilterId, new ItemListValue([Id<MediaItem>.New()], "Event: doesn't fit Number"));

        Assert.False(new SearchDefinition(string.Empty, state, SortChoice.SearchDefault).HasContent);
    }
}
