using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Audio;
using MediaFileClassifier.Infrastructure.AI.Transcription;
using MediaFileClassifier.Testing.Media;
using Microsoft.Extensions.DependencyInjection;
using static MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails.ThumbnailTestSupport;

namespace MediaFileClassifier.Infrastructure.Tests.AI.Transcription;

/// <summary>
/// Tests for <see cref="SileroSpeechDetector"/> (E06-S09-T03) with the bundled model. Reading the sample videos needs
/// FFmpeg, so those tests skip without it, such as on CI; the others run everywhere.
/// </summary>
public sealed class SileroSpeechDetectorTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void BundledModel_IsNextToTheBinaries() => Assert.True(File.Exists(SileroSpeechDetector.DefaultModelPath), SileroSpeechDetector.DefaultModelPath);

    [Fact]
    public async Task DetectAsync_Silence_FindsNoSpeech()
    {
        var spans = await WhisperTestModel.SpeechDetector.DetectAsync(Window(new float[AudioFormat.SampleRate * 5]), Token);

        Assert.Empty(spans);
    }

    [Fact]
    public async Task DetectAsync_Tone_FindsNoSpeech()
    {
        var tone = new float[AudioFormat.SampleRate * 3];
        for (var i = 0; i < tone.Length; i++)
        {
            tone[i] = 0.5f * MathF.Sin(2 * MathF.PI * 440 * i / AudioFormat.SampleRate);
        }

        Assert.Empty(await WhisperTestModel.SpeechDetector.DetectAsync(Window(tone), Token));
    }

    [Fact]
    public async Task DetectAsync_MusicOnlyVideo_FindsNoSpeech()
    {
        var samples = await ReadSamplesAsync(SampleMedia.MusicVideo);

        Assert.Empty(await WhisperTestModel.SpeechDetector.DetectAsync(Window(samples), Token));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ru")]
    public async Task DetectAsync_SpeechVideo_FindsTheVoiceAfterTheSilence(string language)
    {
        var samples = await ReadSamplesAsync(language == "en" ? SampleMedia.EnglishSpeechVideo : SampleMedia.RussianSpeechVideo);

        var spans = await WhisperTestModel.SpeechDetector.DetectAsync(Window(samples), Token);

        // The voice starts after one second of silence and ends before 6.5 s.
        Assert.NotEmpty(spans);
        Assert.InRange(spans[0].Start, TimeSpan.FromSeconds(0.8), TimeSpan.FromSeconds(1.5));
        Assert.InRange(spans[^1].End, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(6.5));
        Assert.True(spans.Sum(span => (span.End - span.Start).TotalSeconds) > 3);
    }

    [Fact]
    public async Task DetectAsync_WindowLaterInTheMedia_OffsetsTheSpeech()
    {
        var samples = await ReadSamplesAsync(SampleMedia.EnglishSpeechVideo);

        var spans = await WhisperTestModel.SpeechDetector.DetectAsync(new AudioWindow(1, TimeSpan.FromMinutes(10), samples, IsLast: true), Token);

        Assert.NotEmpty(spans);
        Assert.All(spans, span => Assert.InRange(span.Start, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(7)));
    }

    [Fact]
    public async Task DetectAsync_Cancelled_Throws()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WhisperTestModel.SpeechDetector.DetectAsync(Window(new float[AudioFormat.SampleRate]), cancellation.Token));
    }

    [Fact]
    public async Task DetectAsync_ModelMissing_IsModelMissing()
    {
        using var detector = new SileroSpeechDetector(Path.Combine(Path.GetTempPath(), $"mfc-no-vad-{Guid.NewGuid():N}.bin"), () => 1);

        var exception = await Assert.ThrowsAsync<AiProviderException>(() => detector.DetectAsync(Window(new float[AudioFormat.SampleRate]), Token));

        Assert.Equal(AiFailureKind.ModelMissing, exception.Kind);
    }

    [Fact]
    public async Task DetectAsync_DamagedModel_IsProviderError()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mfc-damaged-vad-{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(path, [1, 2, 3, 4], Token);
        try
        {
            using var detector = new SileroSpeechDetector(path, () => 1);

            var exception = await Assert.ThrowsAsync<AiProviderException>(() => detector.DetectAsync(Window(new float[AudioFormat.SampleRate]), Token));

            Assert.Equal(AiFailureKind.ProviderError, exception.Kind);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static AudioWindow Window(float[] samples) => new(0, TimeSpan.Zero, samples, IsLast: true);

    private static async Task<float[]> ReadSamplesAsync(string path)
    {
        RequireFfmpeg();
        using var services = CreateServices();
        float[] samples = [];
        var result = await services.GetRequiredService<IAudioExtractor>().ExtractAsync(
            Content(path),
            null,
            AudioExtractionOptions.Default,
            (window, _) =>
            {
                samples = window.Samples.ToArray();
                return Task.CompletedTask;
            },
            Token);
        Assert.Equal(AudioExtractionStatus.Extracted, result.Status);
        return samples;
    }
}
