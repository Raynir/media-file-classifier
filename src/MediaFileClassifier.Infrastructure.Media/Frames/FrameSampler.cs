using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Abstractions.Hashing;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Video;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Media.Frames;

/// <summary>
/// Samples the keyframes of videos and animated images (E06-S02-T02, T03). Video frames come from FFmpeg, one exact
/// seek per position, so the cost doesn't grow with the duration; GIF and WebP frames are decoded with SkiaSharp and
/// sampled by display time. The positions follow
/// the scene changes when the options ask for it (E06-S13). Without FFmpeg a video gets no frames and
/// <see cref="FrameSamplingWarnings.FrameSamplingFfmpegUnavailable"/>.
/// </summary>
/// <param name="capabilities">Tells whether FFmpeg was found at startup.</param>
/// <param name="locator">Finds <c>ffmpeg</c>.</param>
/// <param name="hasher">Hashes the frames, for near-duplicate removal.</param>
/// <param name="logger">Logger.</param>
public sealed partial class FrameSampler(
    ICapabilityService capabilities,
    FfprobeLocator locator,
    IPerceptualHasher hasher,
    ILogger<FrameSampler> logger) : IFrameSampler
{
    /// <summary>
    /// After this many FFmpeg timeouts in a row, the remaining positions of a video are skipped.
    /// </summary>
    internal const int MaxConsecutiveTimeouts = 2;

    /// <summary>
    /// After this many positions in a row without a readable frame, the remaining ones are skipped: a damaged file can
    /// claim a duration of years. More than the default 16 frames, so it never applies to those.
    /// </summary>
    internal const int MaxConsecutiveMisses = 20;

    /// <summary>
    /// Gets what creates the store of an item's pixels; tests replace it.
    /// </summary>
    internal Func<FramePixelStore> CreateStore { get; init; } = () => new FramePixelStore();

    /// <inheritdoc />
    public async Task<FrameSample> SampleAsync(
        MediaContent content,
        MediaFormatDetection format,
        TechnicalMetadata metadata,
        FrameSamplingOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (format.MediaType is not (MediaType.Video or MediaType.AnimatedImage))
        {
            throw new ArgumentException($"Frames are sampled from videos and animated images, not {format.MediaType}.", nameof(format));
        }

        try
        {
            return format.MediaType is MediaType.Video
                ? await WithStoreAsync(store => SampleVideoAsync(content, metadata, options, store, cancellationToken)).ConfigureAwait(false)
                : await WithStoreAsync(store => SampleAnimationAsync(content, metadata, options, store, cancellationToken)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, content.ItemId.Value, ex);
            return FrameSample.Failed(new(ex is FrameStorageException ? FrameSamplingWarnings.FrameSamplingStorageFailed : FrameSamplingWarnings.FrameSamplingFailed, ex.Message));
        }
    }

    // The store goes to the caller with the frames, or is released here when there are none: a failure or a cancellation
    // leaves no temporary file.
    private async Task<FrameSample> WithStoreAsync(Func<FramePixelStore, Task<FrameSample>> sample)
    {
        var store = CreateStore();
        FrameSample? result = null;
        try
        {
            result = await sample(store).ConfigureAwait(false);
            return result;
        }
        finally
        {
            if (result?.Storage is null)
            {
                store.Dispose();
            }
        }
    }

    private async Task<FrameSample> SampleVideoAsync(MediaContent content, TechnicalMetadata metadata, FrameSamplingOptions options, FramePixelStore store, CancellationToken cancellationToken)
    {
        var folder = capabilities.Get(KnownCapabilities.VideoAnalysis).IsAvailable ? locator.FindFfmpegFolder() : null;
        if (folder is null)
        {
            return FrameSample.Failed(new(FrameSamplingWarnings.FrameSamplingFfmpegUnavailable));
        }

        await using var file = await LocalMediaFile.CreateAsync(content, cancellationToken).ConfigureAwait(false);
        var selector = new FrameSelector<Candidate>(options);
        Exception? lastError = null;
        var timeouts = 0;
        var misses = 0;
        var buffer = new MemoryStream();
        var positions = await PositionsAsync(content, folder, file.Path, metadata.Duration, options, cancellationToken).ConfigureAwait(false);
        var read = 0;
        foreach (var position in positions)
        {
            options.Progress?.Report(new FrameReadProgress(read++, positions.Count));

            if (misses >= MaxConsecutiveMisses)
            {
                LogStoppedReading(logger, content.ItemId.Value, misses, position);
                break;
            }

            // Until this position gives a frame.
            misses++;
            SKBitmap? frame;
            try
            {
                frame = await FfmpegFrameReader.ReadFrameAsync(folder, file.Path, position, options.MaxLongestEdge, buffer, cancellationToken).ConfigureAwait(false);
                timeouts = 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // One unreadable position, e.g. a damaged stretch, doesn't lose the others. A file that makes FFmpeg
                // hang twice in a row is given up on, so it doesn't hold a worker for every position's timeout.
                lastError = ex;
                buffer = new MemoryStream();
                if (ex is OperationCanceledException && ++timeouts >= MaxConsecutiveTimeouts)
                {
                    break;
                }

                continue;
            }

            if (frame is not null)
            {
                misses = 0;
                using (frame)
                {
                    Offer(selector, store, frame, position, frameNumber: null);
                }
            }
        }

        if (misses < MaxConsecutiveMisses)
        {
            options.Progress?.Report(new FrameReadProgress(positions.Count, positions.Count));
        }

        if (selector.Offered == 0)
        {
            return FrameSample.Failed(new(FrameSamplingWarnings.FrameSamplingFailed, lastError?.Message ?? "FFmpeg read no frame."));
        }

        return Result(selector, store);
    }

    // Scene detection only improves the choice of positions, so whatever goes wrong with it leaves the uniform ones.
    private async Task<IReadOnlyList<TimeSpan>> PositionsAsync(
        MediaContent content, string folder, string path, TimeSpan? duration, FrameSamplingOptions options, CancellationToken cancellationToken)
    {
        if (options.DetectScenes && duration is { } length && length > TimeSpan.Zero)
        {
            try
            {
                var cuts = await SceneDetector.FindCutsAsync(folder, path, length, options, cancellationToken).ConfigureAwait(false);
                var positions = FramePositions.ForScenes(length, cuts, options);
                if (positions.Count > 0)
                {
                    return positions;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogSceneDetectionFailed(logger, content.ItemId.Value, ex);
            }
        }

        return FramePositions.ForVideo(duration, options);
    }

    private async Task<FrameSample> SampleAnimationAsync(MediaContent content, TechnicalMetadata metadata, FrameSamplingOptions options, FramePixelStore store, CancellationToken cancellationToken)
    {
        using var data = await SkiaDecoding.ReadAsync(content, cancellationToken).ConfigureAwait(false);
        using var codec = SkiaDecoding.OpenCodec(data);
        var frames = codec.FrameInfo;
        var delays = frames.Select(frame => TimeSpan.FromMilliseconds(frame.Duration)).ToArray();
        var picks = FramePositions.ForAnimation(delays, options);
        var selector = new FrameSelector<Candidate>(options);

        // Frames build on earlier ones, so they are decoded in order onto one canvas, as they are shown.
        using var canvas = new SKBitmap(SkiaDecoding.TargetInfo(codec.Info.Size));
        var next = 0;
        for (var frame = 0; frame <= picks[^1]; frame++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AnimatedImageThumbnailer.DecodeFrame(codec, canvas, frame, frames.Length == 0 ? -1 : frames[frame].RequiredFrame);
            if (frame != picks[next])
            {
                continue;
            }

            next++;
            var copy = canvas.Copy() ?? throw new InvalidOperationException("Not enough memory to copy the frame.");
            using var upright = OrientationTransform.Apply(copy, metadata.Orientation);
            using var scaled = ThumbnailEncoder.ScaleDown(upright, options.MaxLongestEdge);
            Offer(selector, store, scaled ?? upright, FramePositions.StartOf(delays, frame), frame);
        }

        return Result(selector, store);
    }

    private void Offer(FrameSelector<Candidate> selector, FramePixelStore store, SKBitmap frame, TimeSpan timestamp, int? frameNumber)
    {
        // Composited over white, as the perceptual hash sees transparency, so the analyzers get opaque pixels.
        using var flat = new SKBitmap(new SKImageInfo(frame.Width, frame.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(flat))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(frame, 0, 0);
        }

        // Hashed and stored without a copy: a long video has hundreds of frames of a few MB each (MFC-1244).
        var pixels = flat.GetPixelSpan();
        var hash = hasher.ComputeFromPixels(pixels, flat.Width, flat.Height);
        var statistics = FrameStatistics.Measure(flat);
        var candidate = new Candidate(timestamp, frameNumber, hash, flat.Width, flat.Height);
        if (selector.Offer(candidate, hash, statistics.IsBlankVideoFrame, statistics.MeanLuma))
        {
            candidate.Pixels = store.Add(pixels);
        }
        else if (statistics.IsBlankVideoFrame && store.IsEmpty)
        {
            // Kept if every frame is blank, so not once another frame is kept. The selector holds at most one of these.
            candidate.Pixels = FramePixels.InMemory(pixels.ToArray());
        }
    }

    private static FrameSample Result(FrameSelector<Candidate> selector, FramePixelStore store) => new()
    {
        Storage = store,
        FramesRead = selector.Offered,
        Frames = [.. selector.Kept.Select((candidate, index) => new SampledFrame
        {
            Index = index,
            Timestamp = candidate.Timestamp,
            FrameNumber = candidate.FrameNumber,
            PerceptualHash = candidate.Hash,
            Width = candidate.Width,
            Height = candidate.Height,
            Pixels = candidate.Pixels!,
        })],
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't sample the frames of item {ItemId}")]
    private static partial void LogFailed(ILogger logger, Guid itemId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't detect the scenes of item {ItemId}; its keyframes are spread evenly")]
    private static partial void LogSceneDetectionFailed(ILogger logger, Guid itemId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stopped reading item {ItemId} before {Position}: {Misses} positions in a row had no frame")]
    private static partial void LogStoppedReading(ILogger logger, Guid itemId, int misses, TimeSpan position);

    private sealed record Candidate(TimeSpan Timestamp, int? FrameNumber, ulong Hash, int Width, int Height)
    {
        /// <summary>
        /// Gets or sets the pixels, set for the frames that may be kept.
        /// </summary>
        public FramePixels? Pixels { get; set; }
    }
}
