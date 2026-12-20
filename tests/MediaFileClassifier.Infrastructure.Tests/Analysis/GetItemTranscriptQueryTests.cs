using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.Tests.Import;
using MediaFileClassifier.Testing.AI;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Analysis.UpdateAnalysisProfile;
using MediaFileClassifier.UseCases.Transcripts.GetItemTranscript;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Infrastructure.Tests.Analysis;

/// <summary>
/// What the Transcript tab shows for a video (E06-S09-T06, D888–D890): the stored transcript, or the reason there is
/// none, in the order of the design (a stored result first, then FFmpeg, the profile switch, the speech model).
/// </summary>
public sealed class GetItemTranscriptQueryTests : IAsyncDisposable
{
    private ImportTestBed? bed;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (bed is not null)
        {
            await bed.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(TranscriptKind.Speech, TranscriptTabState.Transcript)]
    [InlineData(TranscriptKind.NoSpeech, TranscriptTabState.NoSpeech)]
    [InlineData(TranscriptKind.NoAudio, TranscriptTabState.NoAudio)]
    public async Task StoredResult_ShowsItsKind_EvenWithoutFfmpegOrAModel(TranscriptKind kind, TranscriptTabState expected)
    {
        var video = await StartAsync(provider: false, ffmpeg: false);
        await StoreAsync(video, kind);

        var view = await QueryAsync(video);

        Assert.Equal(expected, view.State);
        Assert.Equal(kind, view.Transcript!.Transcript.Kind);
        Assert.Equal(kind == TranscriptKind.Speech ? 1 : 0, view.Transcript.Segments.Count);
    }

    [Fact]
    public async Task NoTranscript_WithoutFfmpeg_SaysFfmpegIsMissing_BeforeAnythingElse()
    {
        var video = await StartAsync(provider: false, ffmpeg: false);
        await SwitchOffAsync();

        Assert.Equal(TranscriptTabState.FfmpegMissing, (await QueryAsync(video)).State);
    }

    [Fact]
    public async Task NoTranscript_SwitchedOffInTheProfile_SaysSo()
    {
        var video = await StartAsync(provider: true, ffmpeg: true);
        await SwitchOffAsync();

        Assert.Equal(TranscriptTabState.SwitchedOff, (await QueryAsync(video)).State);
    }

    [Fact]
    public async Task NoTranscript_WithoutASpeechProvider_NeedsAModel()
    {
        var video = await StartAsync(provider: false, ffmpeg: true);

        Assert.Equal(TranscriptTabState.NoModel, (await QueryAsync(video)).State);
    }

    [Fact]
    public async Task NoTranscript_ProviderWaitsForItsModel_NeedsAModel()
    {
        var video = await StartAsync(provider: true, ffmpeg: true, new ProviderHealth(ProviderHealthStatus.ModelMissing));
        await bed!.Get<IAiProviderRegistry>().CheckHealthAsync(Token);

        Assert.Equal(TranscriptTabState.NoModel, (await QueryAsync(video)).State);
    }

    [Fact]
    public async Task NoTranscript_EverythingInPlace_IsNotTranscribedYet()
    {
        var video = await StartAsync(provider: true, ffmpeg: true);

        var view = await QueryAsync(video);

        Assert.Equal(TranscriptTabState.NotYet, view.State);
        Assert.Null(view.Transcript);
    }

    [Fact]
    public async Task NoTranscript_LastRunFailed_SaysFailed()
    {
        var video = await StartAsync(provider: true, ffmpeg: true);
        var state = AnalyzerState.Failed(video.Id, AnalyzerKeys.Transcript, AnalyzerReasons.AudioFailed, null, null, false, DateTimeOffset.UnixEpoch);
        await bed!.Library.AnalyzerStates.SetAsync([state], Token);

        Assert.Equal(TranscriptTabState.Failed, (await QueryAsync(video)).State);
    }

    private async Task<MediaItem> StartAsync(bool provider, bool ffmpeg, ProviderHealth? health = null)
    {
        var bedClock = new ManualClock();
        bed = await ImportTestBed.CreateAsync(configure: services =>
            services.AddSingleton<IAiProviderRegistry>(provider
                ? new AiProviderRegistry([new FakeTranscriptionProvider(new FakeProviderBehavior { Health = health ?? ProviderHealth.Healthy })], bedClock)
                : new AiProviderRegistry([], bedClock)));
        var capabilities = bed.Get<ICapabilityService>();
        if (ffmpeg)
        {
            capabilities.SetAvailable(KnownCapabilities.VideoAnalysis);
        }
        else
        {
            capabilities.SetUnavailable(KnownCapabilities.VideoAnalysis, CapabilityReasons.FfmpegMissing());
        }

        var item = bed.LibraryBed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        return item;
    }

    private Task SwitchOffAsync() =>
        bed!.Sender.Send(
            new UpdateAnalysisProfileCommand(AnalysisProfile.Default.With(new AnalyzerSettings(AnalyzerKeys.Transcript) { Enabled = false })),
            Token);

    private Task<ItemTranscriptView> QueryAsync(MediaItem video) => bed!.Sender.Send(new GetItemTranscriptQuery(video.Id), Token);

    private async Task StoreAsync(MediaItem item, TranscriptKind kind)
    {
        var clock = bed!.LibraryBed.Clock;
        var run = AnalysisRun.Start(item.Id, AnalyzerKeys.Transcript, bed.LibraryBed.Model, null, clock.Tick());
        run.Complete(clock.Tick());
        var state = AnalyzerState.Done(item.Id, AnalyzerKeys.Transcript, run.Id, clock.Tick());
        var now = clock.Tick();
        var transcript = ItemTranscript.For(run, kind, "en", kind == TranscriptKind.Speech ? [(TimeSpan.Zero, TimeSpan.FromSeconds(4), "Hello there")] : [], now);
        await bed.Library.AnalyzerStates.StoreTranscriptRunAsync(
            run,
            kind == TranscriptKind.Speech ? [AiFieldValue.For(run, DescriptiveField.Transcript, FieldValue.FromText(transcript.Text), null, now)] : [],
            1,
            state,
            transcript,
            false,
            Token);
    }
}
