using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.UseCases.Analysis.Keyframes;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Analysis;

/// <summary>
/// Tests for <see cref="ItemKeyframeSampler"/>, the one place that samples an item's keyframes and stores their rows
/// and pictures (MFC-1008).
/// </summary>
public sealed class ItemKeyframeSamplerTests : IAsyncLifetime
{
    private readonly StubSampler sampler = new();
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task SampleAndStore_SamplesOnce_AndStoresTheRowsAndPicturesOfTheSameFrames()
    {
        var item = await AddItemAsync();

        var frames = await Create().SampleAndStoreAsync(bed.Library, Content(item), Format, Metadata(item), null, null, Token);

        Assert.Equal(1, sampler.Calls);
        Assert.Equal(3, frames.Frames.Count);
        Assert.Equal(
            frames.Frames.Select(frame => frame.Keyframe.Id),
            (await bed.Library.Keyframes.GetForItemAsync(item.Id, Token)).Select(keyframe => keyframe.Id));
        Assert.All(frames.Frames, frame => Assert.Equal(4 * 2 * 4, frame.ReadImage().Data.Length));
        Assert.Equal(3, Pictures(item).Length);
    }

    [Fact]
    public async Task SampleAndStore_WithoutFrames_ReturnsTheWarnings_AndKeepsTheEarlierKeyframes()
    {
        var item = await AddItemAsync();
        var keyframeSampler = Create();
        var earlier = await keyframeSampler.SampleAndStoreAsync(bed.Library, Content(item), Format, Metadata(item), null, null, Token);
        sampler.Fail = true;

        var frames = await keyframeSampler.SampleAndStoreAsync(bed.Library, Content(item), Format, Metadata(item), null, null, Token);

        Assert.Empty(frames.Frames);
        Assert.Equal(FrameSamplingWarnings.FrameSamplingFailed, Assert.Single(frames.Warnings).Code);
        Assert.Equal(
            earlier.Frames.Select(frame => frame.Keyframe.Id),
            (await bed.Library.Keyframes.GetForItemAsync(item.Id, Token)).Select(keyframe => keyframe.Id));
        Assert.Equal(3, Pictures(item).Length);
    }

    [Fact]
    public async Task SampleAndStore_FailsWhileStoring_ReleasesTheFramesPixels()
    {
        var unknown = bed.NewItem(2);

        // The item isn't in the library, so its keyframes can't be stored.
        await Assert.ThrowsAnyAsync<Exception>(
            () => Create().SampleAndStoreAsync(bed.Library, Content(unknown), Format, Metadata(unknown), null, null, Token));

        Assert.Equal(1, sampler.Calls);
        Assert.True(sampler.Storage.IsDisposed);
    }

    [Fact]
    public async Task SampleAndStore_CancelledWhileSampling_StoresNothing_AndKeepsTheEarlierKeyframes()
    {
        var item = await AddItemAsync();
        var keyframeSampler = Create();
        var earlier = await keyframeSampler.SampleAndStoreAsync(bed.Library, Content(item), Format, Metadata(item), null, null, Token);
        sampler.Cancel = true;

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => keyframeSampler.SampleAndStoreAsync(bed.Library, Content(item), Format, Metadata(item), null, null, Token));

        Assert.Equal(
            earlier.Frames.Select(frame => frame.Keyframe.Id),
            (await bed.Library.Keyframes.GetForItemAsync(item.Id, Token)).Select(keyframe => keyframe.Id));
        Assert.Equal(3, Pictures(item).Length);
    }

    [Fact]
    public async Task SampleAndStore_WithoutAPictureStore_StoresOnlyTheRows()
    {
        var item = await AddItemAsync();

        var frames = await new ItemKeyframeSampler(sampler).SampleAndStoreAsync(bed.Library, Content(item), Format, Metadata(item), null, null, Token);

        Assert.Equal(3, (await bed.Library.Keyframes.GetForItemAsync(item.Id, Token)).Count);
        Assert.Equal(3, frames.Frames.Count);
        Assert.Empty(Pictures(item));
    }

    [Fact]
    public async Task SampleAndStore_WithoutSettings_DetectsScenes_WithTheDefaultLimit()
    {
        var item = await AddItemAsync();

        await Create().SampleAndStoreAsync(bed.Library, Content(item), Format, Metadata(item), null, null, Token);

        Assert.True(sampler.Options!.DetectScenes);
        Assert.Equal(TimeSpan.FromMinutes(10), sampler.Options.FullSceneDetectionLimit);
    }

    [Fact]
    public async Task SampleAndStore_ChangedSettings_ApplyToTheNextItem()
    {
        var item = await AddItemAsync();
        var settings = new InMemorySettingsStore();
        var keyframeSampler = new ItemKeyframeSampler(sampler, settings: () => settings);
        await keyframeSampler.SampleAndStoreAsync(bed.Library, Content(item), Format, Metadata(item), null, null, Token);
        Assert.True(sampler.Options!.DetectScenes);
        settings.SetValue(KeyframeSettings.DetectScenes, false);
        settings.SetValue(KeyframeSettings.FullDetectionMinutes, 45);

        await keyframeSampler.SampleAndStoreAsync(bed.Library, Content(item), Format, Metadata(item), null, null, Token);

        Assert.False(sampler.Options.DetectScenes);
        Assert.Equal(TimeSpan.FromMinutes(45), sampler.Options.FullSceneDetectionLimit);
    }

    [Theory]
    [InlineData(null, null, 16)]
    [InlineData(4, null, 4)]
    [InlineData(256, null, 256)]
    [InlineData(KeyframeSettings.NoVideoFrameLimit, null, VideoFrameLimit.Unlimited)]
    [InlineData(KeyframeSettings.NoVideoFrameLimit, 16, 16)]
    [InlineData(8, 16, 8)]
    [InlineData(64, 1, 4)]
    [InlineData(64, 0, 64)]
    [InlineData(64, -5, 64)]
    public async Task SampleAndStore_ReadsUpToTheSettingsLimit_WhichTheItemsLimitOnlyLowers(int? setting, int? itemLimit, int expected)
    {
        var item = await AddItemAsync();
        var settings = new InMemorySettingsStore();
        if (setting is { } value)
        {
            settings.SetValue(KeyframeSettings.MaxVideoFrames, value);
        }

        await new ItemKeyframeSampler(sampler, settings: () => settings)
            .SampleAndStoreAsync(bed.Library, Content(item), Format, Metadata(item), itemLimit, null, Token);

        Assert.Equal(expected, sampler.Options!.MaxFrames);
    }

    private static MediaFormatDetection Format => new() { MediaType = MediaType.Video };

    private static MediaContent Content(MediaItem item) =>
        new(item.Id, DateTimeOffset.UnixEpoch, _ => throw new InvalidOperationException("The stub sampler doesn't read the file."));

    private static TechnicalMetadata Metadata(MediaItem item) => new() { ItemId = item.Id, ExtractedAt = DateTimeOffset.UnixEpoch };

    private ItemKeyframeSampler Create() => new(sampler, new KeyframeThumbnails(NullLogger<KeyframeThumbnails>.Instance));

    private string[] Pictures(MediaItem item)
    {
        var folder = Path.GetDirectoryName(bed.Library.Layout.GetKeyframeThumbnailPath(item.Id, 0))!;
        return Directory.Exists(folder) ? Directory.GetFiles(folder, LibraryLayout.KeyframeThumbnailSearchPattern(item.Id)) : [];
    }

    private async Task<MediaItem> AddItemAsync()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        return item;
    }

    private sealed class StubSampler : IFrameSampler
    {
        public int Calls { get; private set; }

        public FakeFrameStorage Storage { get; } = new();

        public FrameSamplingOptions? Options { get; private set; }

        public bool Fail { get; set; }

        public bool Cancel { get; set; }

        public Task<FrameSample> SampleAsync(MediaContent content, MediaFormatDetection format, TechnicalMetadata metadata, FrameSamplingOptions options, CancellationToken cancellationToken)
        {
            Calls++;
            Options = options;
            if (Cancel)
            {
                throw new OperationCanceledException();
            }

            if (Fail)
            {
                return Task.FromResult(FrameSample.Failed(new ExtractionWarning(FrameSamplingWarnings.FrameSamplingFailed)));
            }

            var frames = Enumerable.Range(0, 3).Select(index => new SampledFrame
            {
                Index = index,
                Timestamp = TimeSpan.FromSeconds(index),
                PerceptualHash = (ulong)index,
                Width = 4,
                Height = 2,
                Pixels = FramePixels.InMemory(Enumerable.Repeat((byte)(index * 40), 4 * 2 * 4).ToArray()),
            }).ToList();
            return Task.FromResult(new FrameSample { Frames = frames, FramesRead = 3, Storage = Storage });
        }
    }
}
