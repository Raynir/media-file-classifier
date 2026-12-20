using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Audio;
using MediaFileClassifier.Infrastructure.AI.Transcription;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Extensions.DependencyInjection;
using static MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails.ThumbnailTestSupport;

namespace MediaFileClassifier.Infrastructure.Tests.AI.Transcription;

/// <summary>
/// Tests for <see cref="WhisperTranscriptionProvider"/> (E06-S09-T02). The sample videos are read with the real
/// <see cref="IAudioExtractor"/>, so those tests need FFmpeg and a Whisper model (<see cref="WhisperTestModel"/>) and
/// skip without them, such as on CI.
/// </summary>
public sealed class WhisperTranscriptionProviderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TranscribeAsync_EnglishVideo_DetectsEnglishAndTimesTheSpeech()
    {
        var transcript = await TranscribeVideoAsync(SampleMedia.EnglishSpeechVideo, TranscriptionOptions.Default);

        Assert.Equal("en", transcript.Language);
        Assert.Contains("quick brown fox", transcript.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lazy dog", transcript.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("river", transcript.Text, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(transcript.Segments);
        Assert.All(transcript.Segments, segment => Assert.True(segment.Start < segment.End));
        Assert.True(transcript.Segments[^1].End <= TimeSpan.FromSeconds(7));
    }

    [Fact]
    public async Task TranscribeAsync_RussianVideo_DetectsRussian()
    {
        var transcript = await TranscribeVideoAsync(SampleMedia.RussianSpeechVideo, TranscriptionOptions.Default);

        Assert.Equal("ru", transcript.Language);
        Assert.Contains("мыла раму", transcript.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("кошка", transcript.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("подоконник", transcript.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TranscribeAsync_LanguageGiven_KeepsIt()
    {
        var transcript = await TranscribeVideoAsync(SampleMedia.RussianSpeechVideo, new TranscriptionOptions("ru"));

        Assert.Equal("ru", transcript.Language);
        Assert.Contains("кошка", transcript.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TranscribeAsync_MusicOnlyVideo_GivesNoSpeechAndNoText()
    {
        // Whisper alone writes "(upbeat music)" for this clip, and made-up words for longer music (E06-S09-T03).
        var transcript = await TranscribeVideoAsync(SampleMedia.MusicVideo, TranscriptionOptions.Default);

        Assert.Empty(transcript.Segments);
        Assert.Equal(string.Empty, transcript.Text);
    }

    [Fact]
    public async Task TranscribeAsync_DetectorFindsNoSpeech_SkipsWhisper()
    {
        RequireFfmpeg();
        using var provider = WhisperTestModel.CreateProvider(WhisperTestModel.RequireFile(), new NoSpeech());
        var samples = await ReadSamplesAsync(SampleMedia.EnglishSpeechVideo);

        var output = await provider.TranscribeAsync(new AudioWindow(0, TimeSpan.Zero, samples, IsLast: true), new TranscriptionOptions("en"), Token);

        Assert.Empty(output.Value.Segments);
        Assert.Equal("en", output.Value.Language);
    }

    [Fact]
    public async Task TranscribeAsync_WindowLaterInTheMedia_OffsetsTheSegments()
    {
        var path = WhisperTestModel.RequireFile();
        RequireFfmpeg();
        using var provider = WhisperTestModel.CreateProvider(path);
        var samples = await ReadSamplesAsync(SampleMedia.EnglishSpeechVideo);

        var later = await provider.TranscribeAsync(new AudioWindow(1, TimeSpan.FromMinutes(10), samples, IsLast: true), TranscriptionOptions.Default, Token);

        // The speech ends before 7 s. Whisper times segments, not words, so the first one starts at 0 despite the
        // second of silence before the voice.
        Assert.Equal(WhisperTranscriptionProvider.ProviderId, later.ProviderId);
        Assert.Equal(Path.GetFileNameWithoutExtension(path), later.Model.ModelName);
        Assert.NotEmpty(later.Value.Segments);
        Assert.All(later.Value.Segments, segment => Assert.InRange(segment.Start, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(7)));
        Assert.True(later.Value.Segments[^1].End <= TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(7));
    }

    [Fact]
    public async Task TranscribeAsync_Cancelled_Throws()
    {
        using var provider = WhisperTestModel.CreateProvider(WhisperTestModel.RequireFile());
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var silence = new AudioWindow(0, TimeSpan.Zero, new float[AudioFormat.SampleRate * 5], IsLast: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.TranscribeAsync(silence, TranscriptionOptions.Default, cancellation.Token));
    }

    [Fact]
    public async Task WithoutModel_IsModelMissing()
    {
        using var provider = WhisperTestModel.CreateProvider(Path.Combine(Path.GetTempPath(), $"mfc-no-model-{Guid.NewGuid():N}.bin"));
        var silence = new AudioWindow(0, TimeSpan.Zero, new float[AudioFormat.SampleRate], IsLast: true);

        var health = await provider.CheckHealthAsync(Token);
        var exception = await Assert.ThrowsAsync<AiProviderException>(() => provider.TranscribeAsync(silence, TranscriptionOptions.Default, Token));

        Assert.Equal(ProviderHealthStatus.ModelMissing, health.Status);
        Assert.Equal(AiFailureKind.ModelMissing, exception.Kind);
        Assert.Equal("whisper", provider.Model.ModelName);
        Assert.Equal(AiProviderKind.NativeLibrary, provider.Kind);
    }

    [Fact]
    public async Task CheckHealthAsync_WithModel_IsHealthy()
    {
        using var provider = WhisperTestModel.CreateProvider(WhisperTestModel.RequireFile());

        Assert.Equal(ProviderHealthStatus.Healthy, (await provider.CheckHealthAsync(Token)).Status);
    }

    [Fact]
    public async Task TranscribeAsync_SizeSwitchedDuringACall_BothCallsFinishAndTheNewSizeIsUsed()
    {
        var path = WhisperTestModel.RequireFile();
        var small = new WhisperModelFile(path, new ModelIdentity(WhisperTranscriptionProvider.ProviderId, "whisper-small"));
        var other = new WhisperModelFile(path, new ModelIdentity(WhisperTranscriptionProvider.ProviderId, "whisper-medium"));
        var current = small;
        var detector = new GatedNoSpeech();
        using var provider = new WhisperTranscriptionProvider(() => current, detector, () => 1, new ManualClock());
        var silence = new AudioWindow(0, TimeSpan.Zero, new float[AudioFormat.SampleRate], IsLast: true);

        var first = provider.TranscribeAsync(silence, TranscriptionOptions.Default, Token);
        await detector.Entered.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
        current = other;
        var second = await provider.TranscribeAsync(silence, TranscriptionOptions.Default, Token);
        detector.Release.SetResult();
        var firstResult = await first.WaitAsync(TimeSpan.FromSeconds(60), Token);

        Assert.Equal("whisper-small", firstResult.Model.ModelName);
        Assert.Equal("whisper-medium", second.Model.ModelName);
    }

    private static async Task<Transcript> TranscribeVideoAsync(string path, TranscriptionOptions options)
    {
        var model = WhisperTestModel.RequireFile();
        RequireFfmpeg();
        using var services = CreateServices();
        using var provider = WhisperTestModel.CreateProvider(model);
        var builder = new TranscriptBuilder();
        var result = await services.GetRequiredService<IAudioExtractor>().ExtractAsync(
            Content(path),
            null,
            AudioExtractionOptions.Default,
            async (window, cancellationToken) => builder.Add(window, (await provider.TranscribeAsync(window, options, cancellationToken)).Value),
            Token);

        Assert.Equal(AudioExtractionStatus.Extracted, result.Status);
        return builder.Build();
    }

    private static async Task<float[]> ReadSamplesAsync(string path)
    {
        using var services = CreateServices();
        float[] samples = [];
        await services.GetRequiredService<IAudioExtractor>().ExtractAsync(
            Content(path),
            null,
            AudioExtractionOptions.Default,
            (window, _) =>
            {
                samples = window.Samples.ToArray();
                return Task.CompletedTask;
            },
            Token);
        return samples;
    }

    // Holds the first call after it chose its model until the test lets it go.
    private sealed class GatedNoSpeech : ISpeechDetector
    {
        private int calls;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<SpeechSpan>> DetectAsync(AudioWindow window, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                Entered.SetResult();
                await Release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return [];
        }
    }

    private sealed class NoSpeech : ISpeechDetector
    {
        public Task<IReadOnlyList<SpeechSpan>> DetectAsync(AudioWindow window, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SpeechSpan>>([]);
    }
}
