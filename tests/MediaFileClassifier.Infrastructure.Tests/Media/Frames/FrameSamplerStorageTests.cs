using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Abstractions.Hashing;
using MediaFileClassifier.Infrastructure.Media.Frames;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails.ThumbnailTestSupport;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Frames;

/// <summary>
/// Tests where <see cref="FrameSampler"/> keeps the frames' pixels (MFC-1244): the same frames from a file as from
/// memory, and no file left after use, a cancellation or a failure.
/// </summary>
public sealed class FrameSamplerStorageTests : IDisposable
{
    private readonly TemporaryFolder folder = new();
    private readonly ServiceProvider services = CreateServices();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        services.Dispose();
        folder.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SampleAsync_FramesInAFile_AreTheSameAsInMemory_AndTheFileGoesWithTheSample(bool video)
    {
        if (video)
        {
            RequireFfmpeg();
        }

        var path = video ? SampleMedia.ActionVideo : SampleMedia.AnimatedGif;
        using var inMemory = await SampleAsync(Sampler(() => new FramePixelStore()), path, Token);
        var inFile = await SampleAsync(Sampler(FileStore), path, Token);

        Assert.True(inMemory.Frames.Count > 1);
        Assert.Empty(inFile.Warnings);
        Assert.Equal(inMemory.FramesRead, inFile.FramesRead);
        Assert.Equal(inMemory.Frames.Select(Facts), inFile.Frames.Select(Facts));
        Assert.All(inMemory.Frames.Zip(inFile.Frames), pair => Assert.Equal(pair.First.Pixels.Read().ToArray(), pair.Second.Pixels.Read().ToArray()));
        Assert.Single(Files());

        inFile.Dispose();

        Assert.Empty(Files());
    }

    [Fact]
    public async Task SampleAsync_CancelledAfterAFrameIsInTheFile_LeavesNoFile()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var filesWhenCancelled = 0;
        var hasher = new CallbackHasher(services.GetRequiredService<IPerceptualHasher>(), call =>
        {
            if (call == 2)
            {
                filesWhenCancelled = Files().Length;
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SampleAsync(Sampler(FileStore, hasher), SampleMedia.AnimatedGif, cancellation.Token));

        Assert.Equal(1, filesWhenCancelled);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task SampleAsync_FailsAfterAFrameIsInTheFile_GivesAWarning_AndLeavesNoFile()
    {
        var hasher = new CallbackHasher(services.GetRequiredService<IPerceptualHasher>(), call =>
        {
            if (call == 2)
            {
                Assert.Single(Files());
                throw new InvalidOperationException("Broken frame.");
            }
        });

        using var sample = await SampleAsync(Sampler(FileStore, hasher), SampleMedia.AnimatedGif, Token);

        Assert.Empty(sample.Frames);
        var warning = Assert.Single(sample.Warnings);
        Assert.Equal((FrameSamplingWarnings.FrameSamplingFailed, "Broken frame."), (warning.Code, warning.Detail));
        Assert.Empty(Files());
    }

    [Fact]
    public async Task SampleAsync_TheTemporaryFolderIsFull_GivesItsOwnWarning()
    {
        var sampler = Sampler(() => new FramePixelStore(0, () => throw new IOException("There is not enough space on the disk.")));

        using var sample = await SampleAsync(sampler, SampleMedia.AnimatedGif, Token);

        Assert.Empty(sample.Frames);
        var warning = Assert.Single(sample.Warnings);
        Assert.Equal((FrameSamplingWarnings.FrameSamplingStorageFailed, "There is not enough space on the disk."), (warning.Code, warning.Detail));
    }

    [Fact]
    public async Task SampleAsync_AVideoClaimingYears_StopsAfterTheLastReadableFrame_AndKeepsWhatItRead()
    {
        RequireFfmpeg();
        var content = Content(SampleMedia.ActionVideo);
        var (format, metadata) = await InspectAsync(services, content, Path.GetFileName(SampleMedia.ActionVideo));
        var logger = new CountingLogger();
        var sampler = new FrameSampler(
            services.GetRequiredService<ICapabilityService>(), services.GetRequiredService<FfprobeLocator>(), services.GetRequiredService<IPerceptualHasher>(), logger);
        var options = FrameSamplingOptions.Default with { MaxFrames = int.MaxValue, Interval = TimeSpan.FromSeconds(1) };

        // 100,000 positions, of which the few real seconds have a frame.
        using var sample = await sampler.SampleAsync(content, format, metadata with { Duration = TimeSpan.FromSeconds(100_000) }, options, Token);

        Assert.NotEmpty(sample.Frames);
        Assert.InRange(sample.FramesRead, 1, (int)metadata.Duration!.Value.TotalSeconds + 1);
        Assert.Equal(1, logger.Warnings);
    }

    private static object Facts(SampledFrame frame) => (frame.Index, frame.Timestamp, frame.FrameNumber, frame.PerceptualHash, frame.Width, frame.Height);

    private string[] Files() => Directory.GetFiles(folder.Path);

    private FramePixelStore FileStore() => new(0, () => FramePixelStore.OpenFile(folder.Path));

    private FrameSampler Sampler(Func<FramePixelStore> createStore, IPerceptualHasher? hasher = null) => new(
        services.GetRequiredService<ICapabilityService>(),
        services.GetRequiredService<FfprobeLocator>(),
        hasher ?? services.GetRequiredService<IPerceptualHasher>(),
        NullLogger<FrameSampler>.Instance)
    {
        CreateStore = createStore,
    };

    private async Task<FrameSample> SampleAsync(FrameSampler sampler, string path, CancellationToken cancellationToken)
    {
        var content = Content(path);
        var (format, metadata) = await InspectAsync(services, content, Path.GetFileName(path));
        return await sampler.SampleAsync(content, format, metadata, FrameSamplingOptions.Default, cancellationToken);
    }

    private sealed class CountingLogger : ILogger<FrameSampler>
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Warnings += logLevel == LogLevel.Warning ? 1 : 0;
    }

    private sealed class CallbackHasher(IPerceptualHasher inner, Action<int> onCall) : IPerceptualHasher
    {
        private int calls;

        public ulong? Compute(Stream content) => inner.Compute(content);

        public ulong ComputeFromPixels(ReadOnlySpan<byte> rgba, int width, int height)
        {
            onCall(++calls);
            return inner.ComputeFromPixels(rgba, width, height);
        }
    }
}
