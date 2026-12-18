using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Search;

namespace MediaFileClassifier.Infrastructure.Tests.Search;

/// <summary>
/// Tests for the best keyframe of a vector hit (E09-S06-T03): the search scores every keyframe vector anyway, and says
/// which one came closest, whether the vectors were written while the library was open or loaded when it opened.
/// </summary>
public sealed class BestKeyframeSearchTests : IAsyncLifetime
{
    private SearchTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await SearchTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task SomethingOnlyAtTheEnd_PointsToTheLastKeyframe_WrittenAndLoaded()
    {
        var video = await AddVideoAsync(1, whole: [1, 1, 1, 0], (0, [1, 0, 0, 0]), (30, [0, 1, 0, 0]), (90, [0, 0, 0, 1]));

        var written = await bed.SearchAsync(new SearchQuery { Vector = bed.Vector(0, 0, 0, 1) });
        await bed.Session.SetCurrentAsync(null);
        await bed.Library.ReopenAsync();
        await bed.Session.SetCurrentAsync(bed.Library.Library);
        await bed.Index.Ready;
        var loaded = await bed.SearchAsync(new SearchQuery { Vector = bed.Vector(0, 0, 0, 1) });

        Assert.Equal(video.Id, Assert.Single(written.Hits).ItemId);
        Assert.Equal(TimeSpan.FromSeconds(90), written.Hits[0].KeyframeTime);
        Assert.Equal(TimeSpan.FromSeconds(90), Assert.Single(loaded.Hits).KeyframeTime);
    }

    [Fact]
    public async Task WholeItemVectorScoresBest_StillPointsToTheBestKeyframe()
    {
        await AddVideoAsync(1, whole: [1, 0, 0, 0], (0, [0, 1, 0, 0]), (12, [1, 1, 0, 0]), (24, [0, 0, 1, 0]));

        var hit = Assert.Single((await bed.SearchAsync(new SearchQuery { Vector = bed.Vector(1, 0, 0, 0) })).Hits);

        Assert.Equal(1f, hit.Similarity!.Value, 3);
        Assert.Equal(TimeSpan.FromSeconds(12), hit.KeyframeTime);
    }

    [Fact]
    public async Task ImagesAndKeywordOnlyHits_HaveNoKeyframe()
    {
        var image = await bed.AddItemAsync(1, title: "beach", vector: [1, 0, 0, 0]);
        var keywordOnly = await bed.AddItemAsync(2, title: "beach");

        var hits = (await bed.SearchAsync(new SearchQuery { Text = "beach", Vector = bed.Vector(1, 0, 0, 0) })).Hits;

        Assert.Equivalent(new[] { image.Id, keywordOnly.Id }, hits.Select(hit => hit.ItemId));
        Assert.All(hits, hit => Assert.Null(hit.KeyframeTime));
    }

    [Fact]
    public async Task HybridSortedByName_KeepsTheKeyframe()
    {
        await AddVideoAsync(1, whole: [1, 1, 0, 0], (5, [1, 0, 0, 0]), (65, [0, 1, 0, 0]));
        await bed.AddItemAsync(2, title: "sunset");

        var hits = (await bed.SearchAsync(new SearchQuery { Text = "sunset", Vector = bed.Vector(0, 1, 0, 0), Sort = SortMode.Name })).Hits;

        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, hit => hit.KeyframeTime == TimeSpan.FromSeconds(65));
    }

    // Adds a video with a whole-item vector and keyframe vectors at the given seconds.
    private async Task<MediaItem> AddVideoAsync(int number, float[] whole, params (int Seconds, float[] Vector)[] frames)
    {
        var item = await bed.AddItemAsync(number);
        var keyframes = frames
            .Select((frame, index) => new Keyframe(Id<Keyframe>.New(), item.Id, index, TimeSpan.FromSeconds(frame.Seconds), null))
            .ToList();
        await bed.Library.Library.Keyframes.ReplaceAsync(item.Id, keyframes, Token);
        var model = bed.Library.Model;
        var now = bed.Library.Clock.Tick();

        // Written keyframes first, to check the repository orders them after the whole-item vector.
        List<Embedding> embeddings =
        [
            .. frames.Select((frame, index) => Embedding.Create(item.Id, model, EmbeddingKind.Image, Unit(frame.Vector), now, keyframes[index].Id)).Reverse(),
            Embedding.Create(item.Id, model, EmbeddingKind.Image, Unit(whole), now),
        ];
        await bed.Library.Library.Embeddings.ReplaceAsync(item.Id, model.Id, embeddings, Token);
        return item;
    }

    private static float[] Unit(float[] vector)
    {
        var norm = MathF.Sqrt(vector.Sum(value => value * value));
        return [.. vector.Select(value => value / norm)];
    }
}
