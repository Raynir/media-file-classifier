using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Audio;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.AI.Imaging;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Media;
using MediaFileClassifier.Testing.AI;
using MediaFileClassifier.UseCases.Analysis.Keyframes;
using MediaFileClassifier.UseCases.Analysis.Pipeline;
using AiTranscript = MediaFileClassifier.Infrastructure.Abstractions.AI.Transcript;
using AiTranscriptSegment = MediaFileClassifier.Infrastructure.Abstractions.AI.TranscriptSegment;

namespace MediaFileClassifier.Infrastructure.Tests.Analysis;

/// <summary>
/// Tests for <see cref="TranscriptItemAnalyzer"/> (E06-S09-T04) against a real library, with a scripted audio extractor
/// and a fake transcription provider, so they need neither FFmpeg nor a Whisper model.
/// </summary>
public sealed class TranscriptItemAnalyzerTests : IAsyncLifetime
{
    private readonly ScriptedAudioExtractor audio = new();
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task Video_WithSpeech_StoresTheJoinedTranscriptWithItsRun()
    {
        var item = await AddItemAsync();
        audio.Windows = 2;
        var provider = new FakeTranscriptionProvider(transcribe: (window, _) => new AiTranscript(
            $"window {window.Index}",
            window.Index == 0 ? "ru" : "en",
            [new AiTranscriptSegment(window.Start + TimeSpan.FromSeconds(1), window.Start + TimeSpan.FromSeconds(2), $"  window {window.Index} speech  ")]));

        var result = await RunAsync(item, provider);

        Assert.Equal(AnalyzerStatus.Done, result.State.Status);
        Assert.True(result.IsStored);
        Assert.Null(result.Failure);
        var stored = Assert.IsType<ItemTranscript>(await bed.Library.Transcripts.GetAsync(item.Id, Token));
        Assert.Equal(TranscriptKind.Speech, stored.Transcript.Kind);
        Assert.Equal(result.State.RunId, stored.Transcript.RunId);
        Assert.Equal(["window 0 speech", "window 1 speech"], stored.Segments.Select(segment => segment.Text));
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(11)], stored.Segments.Select(segment => segment.Start));
        var metadata = await bed.Library.Metadata.GetAsync(item.Id, Token);
        Assert.Equal("window 0 speech\nwindow 1 speech", metadata.GetEffectiveValues().Single(value => value.Field == DescriptiveField.Transcript).Value.Items[0]);
        var run = Assert.Single(metadata.Runs);
        Assert.Equal((AnalyzerKeys.Transcript, AnalysisRunStatus.Completed), (run.Analyzer, run.Status));
        Assert.Equal(AnalyzerStatus.Done, Assert.Single(await bed.Library.AnalyzerStates.GetForItemAsync(item.Id, Token)).Status);
    }

    [Fact]
    public async Task Video_WithoutAudio_IsDoneWithANoAudioTranscript_WithoutTranscribing()
    {
        var item = await AddItemAsync();
        audio.Status = AudioExtractionStatus.NoAudio;
        var calls = 0;
        var provider = new FakeTranscriptionProvider(transcribe: (_, _) => throw new InvalidOperationException($"Called {++calls} times."));

        var result = await RunAsync(item, provider);

        Assert.Equal(AnalyzerStatus.Done, result.State.Status);
        Assert.Equal(TranscriptKind.NoAudio, (await bed.Library.Transcripts.GetAsync(item.Id, Token))!.Transcript.Kind);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Video_WithoutSpeech_IsDoneWithANoSpeechTranscript_ReplacingEarlierText()
    {
        var item = await AddItemAsync();
        await RunAsync(item, new FakeTranscriptionProvider());

        var result = await RunAsync(item, new FakeTranscriptionProvider(transcribe: (_, _) => new AiTranscript(string.Empty, null, [new AiTranscriptSegment(TimeSpan.Zero, TimeSpan.FromSeconds(1), " ")])));

        Assert.Equal(AnalyzerStatus.Done, result.State.Status);
        Assert.Equal(TranscriptKind.NoSpeech, (await bed.Library.Transcripts.GetAsync(item.Id, Token))!.Transcript.Kind);
        Assert.DoesNotContain((await bed.Library.Metadata.GetAsync(item.Id, Token)).GetEffectiveValues(), value => value.Field == DescriptiveField.Transcript);
    }

    [Fact]
    public async Task SizeSwitchedBetweenWindows_FailsRetryablyAndStoresNothing()
    {
        var item = await AddItemAsync();
        audio.Windows = 2;

        var result = await RunAsync(item, new SwitchingTranscriptionProvider());

        Assert.Equal((AnalyzerStatus.Failed, AnalyzerReasons.ModelChanged, true), (result.State.Status, result.State.ReasonCode, result.State.IsRetryable));
        Assert.Null(await bed.Library.Transcripts.GetAsync(item.Id, Token));
    }

    [Fact]
    public async Task FfmpegMissing_FailsRetryablyWithoutFailingTheItem()
    {
        var item = await AddItemAsync();
        audio.Status = AudioExtractionStatus.FfmpegUnavailable;

        var result = await RunAsync(item, new FakeTranscriptionProvider());

        Assert.Equal((AnalyzerStatus.Failed, AnalyzerReasons.FfmpegUnavailable, true), (result.State.Status, result.State.ReasonCode, result.State.IsRetryable));
        Assert.False(result.IsStored);
        Assert.Null(result.Failure);
        Assert.Null(await bed.Library.Transcripts.GetAsync(item.Id, Token));
    }

    [Fact]
    public async Task UnreadableAudio_FailsForGoodWithoutFailingTheItem()
    {
        var item = await AddItemAsync();
        audio.Status = AudioExtractionStatus.Failed;

        var result = await RunAsync(item, new FakeTranscriptionProvider());

        Assert.Equal((AnalyzerStatus.Failed, AnalyzerReasons.AudioFailed, false, "Invalid data"), (result.State.Status, result.State.ReasonCode, result.State.IsRetryable, result.State.Detail));
        Assert.Null(result.Failure);
        Assert.Null(await bed.Library.Transcripts.GetAsync(item.Id, Token));
    }

    [Theory]
    [InlineData(MediaType.Image)]
    [InlineData(MediaType.AnimatedImage)]
    public async Task NotAVideo_IsNotApplicable_WithoutReadingTheAudio(MediaType type)
    {
        var item = await AddItemAsync();

        var result = await RunAsync(item, new FakeTranscriptionProvider(), type);

        Assert.Equal((AnalyzerStatus.NotApplicable, AnalyzerReasons.NotVideo), (result.State.Status, result.State.ReasonCode));
        Assert.Equal(0, audio.Calls);
    }

    [Fact]
    public async Task NoTranscriptionProvider_IsSkipped_WithoutReadingTheAudio()
    {
        var item = await AddItemAsync();

        var result = await RunAsync(item, null);

        Assert.Equal((AnalyzerStatus.Skipped, AnalyzerReasons.NoProvider, true), (result.State.Status, result.State.ReasonCode, result.State.IsRetryable));
        Assert.Equal(0, audio.Calls);
    }

    [Fact]
    public async Task ModelMissing_IsThrownForTheStage()
    {
        var item = await AddItemAsync();
        var provider = new FakeTranscriptionProvider(transcribe: (_, _) => throw new AiProviderException(AiFailureKind.ModelMissing, "fake:transcribe", "No model."));

        var error = await Assert.ThrowsAsync<AiProviderException>(() => RunAsync(item, provider));

        Assert.Equal(AiFailureKind.ModelMissing, error.Kind);
        Assert.Null(await bed.Library.Transcripts.GetAsync(item.Id, Token));
    }

    [Fact]
    public async Task Staged_StagesTheTextButStoresTheTranscript()
    {
        var item = await AddItemAsync();

        await RunAsync(item, new FakeTranscriptionProvider(), staged: true);

        Assert.Equal(TranscriptKind.Speech, (await bed.Library.Transcripts.GetAsync(item.Id, Token))!.Transcript.Kind);
        var metadata = await bed.Library.Metadata.GetAsync(item.Id, Token);
        Assert.DoesNotContain(metadata.GetEffectiveValues(), value => value.Field == DescriptiveField.Transcript);
        Assert.NotNull(metadata.GetStagedRun(AnalyzerKeys.Transcript));
    }

    [Fact]
    public void ToItemTranscript_DropsEmptySegmentsAndKeepsTimesInOrder()
    {
        var run = AnalysisRun.Start(Domain.Identity.Id<MediaItem>.New(), AnalyzerKeys.Transcript, bed.Model, null, bed.Clock.Tick());
        var heard = new AiTranscript(
            "a b",
            "en",
            [
                new AiTranscriptSegment(TimeSpan.FromSeconds(-1), TimeSpan.FromSeconds(1), " a "),
                new AiTranscriptSegment(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), " "),
                new AiTranscriptSegment(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(4), "b"),
            ]);

        var transcript = TranscriptItemAnalyzer.ToItemTranscript(run, AudioExtractionStatus.Extracted, heard, bed.Clock.Tick());

        Assert.Equal(["a", "b"], transcript.Segments.Select(segment => segment.Text));
        Assert.Equal([(TimeSpan.Zero, TimeSpan.FromSeconds(1)), (TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5))], transcript.Segments.Select(segment => (segment.Start, segment.End)));
        Assert.Equal("en", transcript.Transcript.Language);
    }

    private async Task<MediaItem> AddItemAsync()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        return item;
    }

    private Task<AnalyzerResult> RunAsync(MediaItem item, ITranscriptionProvider? provider, MediaType type = MediaType.Video, bool staged = false)
    {
        var registry = new AiProviderRegistry(provider is null ? [] : [provider], bed.Clock);
        var analyzer = new TranscriptItemAnalyzer(registry, audio, bed.Clock);
        var content = new MediaContent(item.Id, DateTimeOffset.UnixEpoch, _ => throw new InvalidOperationException("The scripted extractor reads no file."));
        var inputs = new AnalysisInputs(
            new SkiaAnalysisImageDecoder(TestImages.Converter),
            new ItemKeyframeSampler(new NoFrameSampler()),
            bed.Library,
            content,
            new MediaFormatDetection { MediaType = type },
            new TechnicalMetadata { ItemId = item.Id, ExtractedAt = DateTimeOffset.UnixEpoch },
            analyzer.InputSize);
        var context = new AnalyzerContext(bed.Library, item, inputs, new AnalyzerSettings(AnalyzerKeys.Transcript)) { Staged = staged };
        return analyzer.RunAsync(context, Token);
    }

    /// <summary>
    /// Hands over <see cref="Windows"/> windows of ten seconds of silence, or ends with <see cref="Status"/> at once.
    /// </summary>
    private sealed class ScriptedAudioExtractor : IAudioExtractor
    {
        public AudioExtractionStatus Status { get; set; } = AudioExtractionStatus.Extracted;

        public int Windows { get; set; } = 1;

        public int Calls { get; private set; }

        public async Task<AudioExtraction> ExtractAsync(
            MediaContent content,
            TechnicalMetadata? metadata,
            AudioExtractionOptions options,
            Func<AudioWindow, CancellationToken, Task> onWindow,
            CancellationToken cancellationToken)
        {
            Calls++;
            switch (Status)
            {
                case AudioExtractionStatus.NoAudio:
                    return AudioExtraction.NoAudio;
                case AudioExtractionStatus.FfmpegUnavailable:
                    return AudioExtraction.FfmpegUnavailable;
                case AudioExtractionStatus.Failed:
                    return AudioExtraction.Failed("Invalid data");
            }

            var samples = new float[AudioFormat.SampleRate * 10];
            for (var i = 0; i < Windows; i++)
            {
                await onWindow(new AudioWindow(i, TimeSpan.FromSeconds(10 * i), samples, i == Windows - 1), cancellationToken);
            }

            return new AudioExtraction(AudioExtractionStatus.Extracted, TimeSpan.FromSeconds(10 * Windows));
        }
    }

    // Answers every window with the next model size, as if the size was switched while the video was read.
    private sealed class SwitchingTranscriptionProvider : ITranscriptionProvider
    {
        private int calls;

        public string Id => "fake:switching";

        public string DisplayName => "Switching";

        public AiProviderKind Kind => AiProviderKind.NativeLibrary;

        public ModelIdentity Model => new(ProviderIds.Fake, "size-0", "1");

        public bool IsSupportedOnCurrentPlatform => true;

        public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));

        public Task<AiOutput<AiTranscript>> TranscribeAsync(AudioWindow audio, TranscriptionOptions options, CancellationToken cancellationToken) =>
            Task.FromResult(new AiOutput<AiTranscript>(
                new AiTranscript("speech", "en", [new AiTranscriptSegment(audio.Start, audio.End, "speech")]),
                Id,
                new ModelIdentity(ProviderIds.Fake, $"size-{calls++}", "1"),
                null,
                TimeSpan.Zero));
    }

    private sealed class NoFrameSampler : IFrameSampler
    {
        public Task<FrameSample> SampleAsync(MediaContent content, MediaFormatDetection format, TechnicalMetadata metadata, FrameSamplingOptions options, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The transcript reads no frames.");
    }
}
