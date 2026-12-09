using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.UseCases.Search.FindSimilar;
using MediaFileClassifier.UseCases.Search.SearchMedia;

namespace MediaFileClassifier.Infrastructure.Tests.Search;

/// <summary>
/// Tests for <see cref="FindSimilarQueryHandler"/> (E09-S03-T01) against a real library and search index.
/// </summary>
public sealed class FindSimilarQueryHandlerTests : IAsyncLifetime
{
    private SearchTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await SearchTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task FindSimilar_NearDuplicatesRankAtTheTop_AndTheSourceIsNotAResult()
    {
        var sample = await bed.AddItemAsync(1, vector: [1, 0.1f, 0, 0]);
        var unrelated = await bed.AddItemAsync(2, vector: [0, 0, 1, 0]);
        var resized = await bed.AddItemAsync(3, vector: [1, 0.12f, 0.01f, 0]);
        var related = await bed.AddItemAsync(4, vector: [0.7f, 0.7f, 0, 0]);
        var cropped = await bed.AddItemAsync(5, vector: [1, 0.15f, 0.03f, 0]);

        var results = await SendAsync(new FindSimilarQuery(sample.Id));

        Assert.Equal(SearchMode.Similar, results.Mode);
        Assert.Equal(SemanticSearchStatus.Used, results.Semantic);
        Assert.Equal([resized.Id, cropped.Id, related.Id, unrelated.Id], results.Hits.Select(hit => hit.ItemId));
        Assert.Equal(4, results.TotalCount);
        Assert.All(results.Hits.Take(2), hit => Assert.True(hit.Similarity > 0.99f));
        Assert.All(results.Hits, hit => Assert.False(hit.IsLessRelevant));
        Assert.Empty(results.Terms);
    }

    [Fact]
    public async Task FindSimilar_SeveralItems_FindsMoreLikeTheGroup_AndLeavesTheSelectionOut()
    {
        // Three beach photos, two more beach photos, and outliers of other themes.
        var selected = new[]
        {
            await bed.AddItemAsync(1, vector: [1, 0.1f, 0, 0]),
            await bed.AddItemAsync(2, vector: [1, 0, 0.1f, 0]),
            await bed.AddItemAsync(3, vector: [1, 0.1f, 0.1f, 0]),
        };
        var beach4 = await bed.AddItemAsync(4, vector: [1, 0.05f, 0.05f, 0]);
        var beach5 = await bed.AddItemAsync(5, vector: [0.9f, 0.2f, 0.2f, 0]);
        var city = await bed.AddItemAsync(6, vector: [0, 1, 0, 0]);
        var forest = await bed.AddItemAsync(7, vector: [0, 0, 1, 0]);
        var night = await bed.AddItemAsync(8, vector: [0, 0, 0, 1]);

        var results = await SendAsync(new FindSimilarQuery([.. selected.Select(item => item.Id)]));

        Assert.Equal(SemanticSearchStatus.Used, results.Semantic);
        Assert.Equal(SearchMode.Similar, results.Mode);
        Assert.Equal(5, results.TotalCount);
        Assert.DoesNotContain(results.Hits, hit => selected.Any(item => item.Id == hit.ItemId));
        Assert.Equal([beach4.Id, beach5.Id], results.Hits.Take(2).Select(hit => hit.ItemId));
        var outliers = results.Hits.Where(hit => hit.ItemId == city.Id || hit.ItemId == forest.Id || hit.ItemId == night.Id).ToList();
        Assert.Equal(3, outliers.Count);
        Assert.True(results.Hits[1].Similarity > outliers.Max(hit => hit.Similarity));
    }

    [Fact]
    public async Task FindSimilar_SeveralItems_UsesTheMeanOfTheirVectors_NotTheFirstOne()
    {
        var left = await bed.AddItemAsync(1, vector: [1, 0, 0, 0]);
        var right = await bed.AddItemAsync(2, vector: [0, 1, 0, 0]);
        var nearLeft = await bed.AddItemAsync(3, vector: [0.95f, 0.1f, 0, 0]);
        var between = await bed.AddItemAsync(4, vector: [0.7f, 0.7f, 0, 0]);

        var alone = await SendAsync(new FindSimilarQuery(left.Id));
        var both = await SendAsync(new FindSimilarQuery([left.Id, right.Id]));

        Assert.Equal(nearLeft.Id, alone.Hits[0].ItemId);
        Assert.Equal([between.Id, nearLeft.Id], both.Hits.Select(hit => hit.ItemId));
    }

    [Fact]
    public async Task FindSimilar_SeveralItems_IgnoresTheOnesWithoutAnEmbedding()
    {
        var analyzed = await bed.AddItemAsync(1, vector: [1, 0, 0, 0]);
        var unanalyzed = await bed.AddItemAsync(2);
        var close = await bed.AddItemAsync(3, vector: [0.9f, 0.1f, 0, 0]);
        var far = await bed.AddItemAsync(4, vector: [0, 0, 1, 0]);

        var results = await SendAsync(new FindSimilarQuery([analyzed.Id, unanalyzed.Id]));

        Assert.Equal(SemanticSearchStatus.Used, results.Semantic);
        Assert.Equal([close.Id, far.Id], results.Hits.Select(hit => hit.ItemId));
        Assert.Equal(1, results.UsedItemCount);

        var withAnotherAnalyzed = await SendAsync(new FindSimilarQuery([analyzed.Id, unanalyzed.Id, close.Id]));
        Assert.Equal(2, withAnotherAnalyzed.UsedItemCount);
    }

    [Fact]
    public async Task FindSimilar_SeveralItemsWithoutEmbeddings_AreNotAnalyzed()
    {
        var first = await bed.AddItemAsync(1);
        var second = await bed.AddItemAsync(2);
        await bed.AddItemAsync(3, vector: [1, 0, 0, 0]);

        var results = await SendAsync(new FindSimilarQuery([first.Id, second.Id]));

        Assert.Equal(SemanticSearchStatus.NotAnalyzed, results.Semantic);
        Assert.Empty(results.Hits);
    }

    [Fact]
    public async Task FindSimilar_Video_UsesItsItemLevelVector()
    {
        var video = await bed.AddItemAsync(1);
        var frames = new[]
        {
            new Keyframe(Id<Keyframe>.New(), video.Id, 0, TimeSpan.Zero, 0),
            new Keyframe(Id<Keyframe>.New(), video.Id, 1, TimeSpan.FromSeconds(5), 150),
        };
        await bed.Library.Library.Keyframes.ReplaceAsync(video.Id, frames, Token);

        // The keyframe vectors point elsewhere; only the item-level vector (the mean, D228) is like "match".
        var model = bed.Library.Model;
        await bed.Library.Library.Embeddings.ReplaceAsync(
            video.Id,
            model.Id,
            [
                Embedding.Create(video.Id, model, EmbeddingKind.Image, [0, 0, 1, 0], bed.Library.Clock.Tick(), frames[0].Id),
                Embedding.Create(video.Id, model, EmbeddingKind.Image, [0, 0, 0, 1], bed.Library.Clock.Tick(), frames[1].Id),
                Embedding.Create(video.Id, model, EmbeddingKind.Image, [1, 0, 0, 0], bed.Library.Clock.Tick()),
            ],
            Token);
        var keyframeLike = await bed.AddItemAsync(2, vector: [0, 0, 1, 0.1f]);
        var match = await bed.AddItemAsync(3, vector: [1, 0.05f, 0, 0]);

        var results = await SendAsync(new FindSimilarQuery(video.Id));

        Assert.Equal(match.Id, results.Hits[0].ItemId);
        Assert.Equal(keyframeLike.Id, results.Hits[1].ItemId);
    }

    [Fact]
    public async Task FindSimilar_KeepsToTheFilter()
    {
        var sample = await bed.AddItemAsync(1, vector: [1, 0, 0, 0]);
        await bed.AddItemAsync(2, vector: [1, 0.1f, 0, 0]);

        var results = await SendAsync(new FindSimilarQuery(sample.Id) { Filter = new SearchFilter { FolderId = Id<IndexedFolder>.New() } });

        Assert.Equal(SemanticSearchStatus.Used, results.Semantic);
        Assert.Empty(results.Hits);
        Assert.Equal(0, results.TotalCount);
    }

    [Fact]
    public async Task FindSimilar_AppliesTheActiveFilters()
    {
        var sample = await bed.AddItemAsync(1, vector: [1, 0, 0, 0]);
        await bed.AddItemAsync(2, vector: [1, 0.05f, 0, 0]);
        var favorite = await bed.AddItemAsync(3, vector: [1, 0.3f, 0, 0], configure: item => item.SetFavorite(true, bed.Library.Clock.Tick()));

        var results = await SendAsync(new FindSimilarQuery(sample.Id) { Filters = SearchTestBed.FavoritesOnly });

        Assert.Equal([favorite.Id], results.Hits.Select(hit => hit.ItemId));
        Assert.Equal(1, results.TotalCount);
    }

    [Fact]
    public async Task FindSimilar_ItemWithoutAnEmbedding_IsNotAnalyzed()
    {
        var unanalyzed = await bed.AddItemAsync(1);
        await bed.AddItemAsync(2, vector: [1, 0, 0, 0]);

        var results = await SendAsync(new FindSimilarQuery(unanalyzed.Id));

        Assert.Equal(SearchMode.Similar, results.Mode);
        Assert.Equal(SemanticSearchStatus.NotAnalyzed, results.Semantic);
        Assert.Empty(results.Hits);
    }

    [Fact]
    public async Task FindSimilar_NoLibrary_IsUnavailable()
    {
        var sample = await bed.AddItemAsync(1, vector: [1, 0, 0, 0]);
        var handler = new FindSimilarQueryHandler(bed.Index, new TestSession(null), SearchTestBed.Filters);

        var results = await handler.Handle(new FindSimilarQuery(sample.Id), Token);

        Assert.Equal(SemanticSearchStatus.Unavailable, results.Semantic);
        Assert.Empty(results.Hits);
    }

    private Task<MediaSearchResults> SendAsync(FindSimilarQuery query) =>
        new FindSimilarQueryHandler(bed.Index, bed.Session, SearchTestBed.Filters).Handle(query, Token);
}
