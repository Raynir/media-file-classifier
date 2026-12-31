using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediaFileClassifier.UseCases.Analysis.Keyframes;
using MediaFileClassifier.UseCases.Tests.Libraries;

namespace MediaFileClassifier.UseCases.Tests.Analysis;

/// <summary>
/// The videos that may get more frames after the limit was raised (MFC-1246, D1387).
/// </summary>
public sealed class VideosWithMoreFramesTests
{
    private readonly InMemorySettingsStore store = new();
    private readonly ManualClock clock = new();

    [Fact]
    public void History_GivesTheLimitThatApplied_AndCountsOnlyTheLastOfTypedNumbers()
    {
        var history = new VideoFrameLimitHistory(store, clock);
        var before = clock.GetUtcNow();
        clock.Advance(TimeSpan.FromMinutes(1));
        Change(6);
        Change(64);
        var after = clock.GetUtcNow();
        clock.Advance(TimeSpan.FromMinutes(1));
        Change(KeyframeSettings.NoVideoFrameLimit);

        Assert.Equal(16, history.LimitAt(before));
        Assert.Equal(64, history.LimitAt(after));
        Assert.Equal(VideoFrameLimit.Unlimited, history.LimitAt(clock.GetUtcNow()));
    }

    [Fact]
    public void History_KeepsTheNumberChosenBeforeNoLimit()
    {
        var history = new VideoFrameLimitHistory(store, clock);

        Change(128);
        Change(KeyframeSettings.NoVideoFrameLimit);

        Assert.Equal(128, history.LastNumber);
    }

    [Fact]
    public async Task RaisedLimit_CountsVideosThatMayGain_UntilItGoesBack()
    {
        var history = new VideoFrameLimitHistory(store, clock);
        var library = new FakeOpenLibrary(LibraryLayout.For(Path.GetTempPath(), "x"), "x");
        var session = new FakeLibrarySession();
        await session.SetCurrentAsync(library);
        var handler = new GetVideosWithMoreFramesQueryHandler(session, store, history);

        var full = Add(library, frames: 16, seconds: 60);
        var long1 = Add(library, frames: 3, seconds: 81);
        Add(library, frames: 3, seconds: 80);
        Assert.Empty(await handler.Handle(new GetVideosWithMoreFramesQuery(), TestContext.Current.CancellationToken));

        clock.Advance(TimeSpan.FromMinutes(1));
        Change(64);
        clock.Advance(TimeSpan.FromMinutes(1));

        // Analyzed again under the new limit.
        Add(library, frames: 20, seconds: 100);

        Assert.Equal(
            new HashSet<Id<MediaItem>> { full, long1 },
            [.. await handler.Handle(new GetVideosWithMoreFramesQuery(), TestContext.Current.CancellationToken)]);

        clock.Advance(TimeSpan.FromMinutes(1));
        Change(16);
        Assert.Empty(await handler.Handle(new GetVideosWithMoreFramesQuery(), TestContext.Current.CancellationToken));
    }

    private void Change(int limit) => store.SetValue(KeyframeSettings.MaxVideoFrames, limit);

    private Id<MediaItem> Add(FakeOpenLibrary library, int frames, int seconds)
    {
        var now = clock.GetUtcNow();
        var item = MediaItem.Discover(default, RelativePath.From($"v{library.ItemList.Items.Count}.mp4"), MediaType.Video, 50, now, now, 1, now);
        library.ItemList.Items.Add(item);
        library.ItemList.Durations[item.Id] = TimeSpan.FromSeconds(seconds);
        library.KeyframeList.Analyzed.Add(new AnalyzedKeyframes(item.Id, frames, clock.GetUtcNow()));
        return item.Id;
    }
}
