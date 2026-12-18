using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Audio;
using MediaFileClassifier.Infrastructure.Media.Audio;
using MediaFileClassifier.Testing.Media;
using Microsoft.Extensions.DependencyInjection;
using static MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails.ThumbnailTestSupport;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Audio;

/// <summary>
/// Tests for <see cref="FfmpegAudioExtractor"/> (E06-S09-T01) on the sample media. Tests that run FFmpeg skip where it
/// isn't installed, such as on CI.
/// </summary>
public sealed class FfmpegAudioExtractorTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExtractAsync_SpeechVideo_HandsOverOneWindowOf16KhzMono(bool withPath)
    {
        RequireFfmpeg();

        var (result, windows) = await ExtractAsync(SampleMedia.EnglishSpeechVideo, withPath: withPath);

        Assert.Equal(AudioExtractionStatus.Extracted, result.Status);
        Assert.Null(result.Detail);
        var window = Assert.Single(windows);
        Assert.Equal((0, TimeSpan.Zero, true), (window.Index, window.Start, window.IsLast));
        Assert.Equal(result.Duration, window.Duration);
        Assert.InRange(result.Duration.TotalSeconds, 6.2, 6.6);

        // The voice starts after one second of silence.
        var samples = window.Samples.Span;
        Assert.True(Peak(samples[..(AudioFormat.SampleRate * 9 / 10)]) < 0.01f);
        Assert.True(Peak(samples[(AudioFormat.SampleRate * 3 / 2)..]) > 0.1f);
    }

    [Fact]
    public async Task ExtractAsync_ShortWindows_OverlapAndOnlyTheLastIsMarkedLast()
    {
        RequireFfmpeg();
        var options = AudioExtractionOptions.Default with { WindowLength = TimeSpan.FromSeconds(2), Overlap = TimeSpan.FromSeconds(0.5) };

        var (result, windows) = await ExtractAsync(SampleMedia.EnglishSpeechVideo, options);

        Assert.Equal(AudioExtractionStatus.Extracted, result.Status);
        Assert.Equal(Enumerable.Range(0, windows.Count), windows.Select(window => window.Index));
        Assert.Equal(
            windows.Select((_, index) => TimeSpan.FromSeconds(1.5 * index)),
            windows.Select(window => window.Start));
        Assert.All(windows.SkipLast(1), window => Assert.Equal((TimeSpan.FromSeconds(2), false), (window.Duration, window.IsLast)));
        Assert.True(windows[^1].IsLast);
        Assert.True(windows[^1].Duration > options.Overlap);
        Assert.Equal(result.Duration, windows[^1].End);

        // Each window starts with the last half second of the one before.
        var overlap = (int)AudioFormat.ToSamples(options.Overlap);
        for (var i = 1; i < windows.Count; i++)
        {
            Assert.Equal(windows[i - 1].Samples[^overlap..].ToArray(), windows[i].Samples[..overlap].ToArray());
        }
    }

    [Fact]
    public async Task ExtractAsync_AudioOnlyFile_ReadsTheTrack()
    {
        RequireFfmpeg();

        var (result, windows) = await ExtractAsync(SampleMedia.AudioOnlyMp4);

        Assert.Equal(AudioExtractionStatus.Extracted, result.Status);
        Assert.InRange(result.Duration.TotalSeconds, 0.9, 1.1);
        Assert.True(Peak(Assert.Single(windows).Samples.Span) > 0.1f);
    }

    [Fact]
    public async Task ExtractAsync_VideoWithoutAudio_IsNoAudio()
    {
        RequireFfmpeg();

        var (result, windows) = await ExtractAsync(SampleMedia.HevcVideo);

        Assert.Equal(AudioExtraction.NoAudio, result);
        Assert.Empty(windows);
    }

    [Fact]
    public async Task ExtractAsync_MetadataSaysNoAudio_AnswersWithoutFfmpeg()
    {
        var (result, windows) = await ExtractAsync(SampleMedia.ShortVideo, metadata: new() { ItemId = default, ExtractedAt = Modified, HasAudio = false }, videoAnalysis: false);

        Assert.Equal(AudioExtraction.NoAudio, result);
        Assert.Empty(windows);
    }

    [Fact]
    public async Task ExtractAsync_FfmpegUnavailable_SaysSo()
    {
        var (result, windows) = await ExtractAsync(SampleMedia.ShortVideo, videoAnalysis: false);

        Assert.Equal(AudioExtraction.FfmpegUnavailable, result);
        Assert.Empty(windows);
    }

    [Fact]
    public async Task ExtractAsync_DamagedFile_FailsWithFfmpegsError()
    {
        RequireFfmpeg();

        var (result, windows) = await ExtractAsync(SampleMedia.CorruptJpeg);

        Assert.Equal(AudioExtractionStatus.Failed, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Detail));
        Assert.Empty(windows);
    }

    [Fact]
    public async Task ExtractAsync_HandlerThrows_RethrowsItsException()
    {
        RequireFfmpeg();
        using var services = CreateServices();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<IAudioExtractor>().ExtractAsync(
            Content(SampleMedia.EnglishSpeechVideo), null, AudioExtractionOptions.Default, (_, _) => throw new InvalidOperationException("handler"), Token));

        Assert.Equal("handler", exception.Message);
    }

    [Fact]
    public async Task ExtractAsync_CancelledDuringAWindow_Throws()
    {
        RequireFfmpeg();
        using var services = CreateServices();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var options = AudioExtractionOptions.Default with { WindowLength = TimeSpan.FromSeconds(1), Overlap = TimeSpan.Zero };
        var windows = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => services.GetRequiredService<IAudioExtractor>().ExtractAsync(
            Content(SampleMedia.EnglishSpeechVideo),
            null,
            options,
            (_, _) =>
            {
                windows++;
                cancellation.Cancel();
                return Task.CompletedTask;
            },
            cancellation.Token));

        Assert.Equal(1, windows);
    }

    [Theory]
    [InlineData("[out#0/s16le @ 0000020c3752b180] Output file does not contain any stream\nError opening output file pipe:1.\nError opening output files: Invalid argument\n", true)]
    [InlineData("Output file #0 does not contain any stream\n", true)]
    [InlineData("[mjpeg @ 0000020aa66185c0] No JPEG data found in image\n[out#0/s16le @ 0000020aa6618780] Output file does not contain any stream\n", false)]
    [InlineData("pipe:1: Invalid data found when processing input\n", false)]
    [InlineData("", false)]
    public void SaysNoAudioStream_OnlyForTheNoStreamMessages(string errorOutput, bool expected)
        => Assert.Equal(expected, FfmpegAudioExtractor.SaysNoAudioStream(errorOutput));

    [Fact]
    public void BuildArguments_MapsTheFirstAudioTrackTo16KhzMonoOnThePipe()
    {
        var arguments = string.Join(' ', FfmpegAudioExtractor.BuildArguments(@"C:\media\a b.mp4"));

        Assert.Contains(@"-i C:\media\a b.mp4", arguments, StringComparison.Ordinal);
        Assert.Contains("-map 0:a:0? -vn", arguments, StringComparison.Ordinal);
        Assert.Contains("-ac 1 -ar 16000 -acodec pcm_s16le -f s16le pipe:1", arguments, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.5, 0, 60)]
    [InlineData(10, -1, 60)]
    [InlineData(10, 5, 60)]
    [InlineData(10, 1, 0)]
    public void Validate_OutOfRange_Throws(double windowSeconds, double overlapSeconds, double stallSeconds)
    {
        var options = new AudioExtractionOptions
        {
            WindowLength = TimeSpan.FromSeconds(windowSeconds),
            Overlap = TimeSpan.FromSeconds(overlapSeconds),
            StallTimeout = TimeSpan.FromSeconds(stallSeconds),
        };

        Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
    }

    [Fact]
    public void AudioFormat_ConvertsBetweenSamplesAndTime()
    {
        Assert.Equal(TimeSpan.FromSeconds(1.5), AudioFormat.ToTime(24_000));
        Assert.Equal(24_000, AudioFormat.ToSamples(TimeSpan.FromSeconds(1.5)));
    }

    private static async Task<(AudioExtraction Result, List<AudioWindow> Windows)> ExtractAsync(
        string path,
        AudioExtractionOptions? options = null,
        TechnicalMetadata? metadata = null,
        bool videoAnalysis = true,
        bool withPath = true)
    {
        using var services = CreateServices(videoAnalysis);
        var windows = new List<AudioWindow>();
        var result = await services.GetRequiredService<IAudioExtractor>().ExtractAsync(
            Content(path, withPath),
            metadata,
            options ?? AudioExtractionOptions.Default,
            (window, _) =>
            {
                // The buffer is reused, so keep a copy.
                windows.Add(window with { Samples = window.Samples.ToArray() });
                return Task.CompletedTask;
            },
            Token);
        return (result, windows);
    }

    private static float Peak(ReadOnlySpan<float> samples)
    {
        var peak = 0f;
        foreach (var sample in samples)
        {
            peak = Math.Max(peak, Math.Abs(sample));
        }

        return peak;
    }
}
