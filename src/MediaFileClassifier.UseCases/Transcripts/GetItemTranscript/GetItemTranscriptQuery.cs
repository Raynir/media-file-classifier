using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Transcripts.GetItemTranscript;

/// <summary>
/// Gets what a video's Transcript tab shows (E06-S09-T06, D888–D890): the stored transcript, or the reason there is
/// none.
/// </summary>
/// <param name="ItemId">The video.</param>
public sealed record GetItemTranscriptQuery(Id<MediaItem> ItemId) : IRequest<ItemTranscriptView>;

/// <summary>
/// What the Transcript tab shows for a video.
/// </summary>
public enum TranscriptTabState
{
    /// <summary>Speech was transcribed: the segments show.</summary>
    Transcript,

    /// <summary>The video has audio but no speech.</summary>
    NoSpeech,

    /// <summary>The video has no audio track.</summary>
    NoAudio,

    /// <summary>FFmpeg isn't installed, so no video can be transcribed.</summary>
    FfmpegMissing,

    /// <summary>No speech model is installed.</summary>
    NoModel,

    /// <summary>The "Transcribe speech in videos" switch is off.</summary>
    SwitchedOff,

    /// <summary>The video hasn't been transcribed (analysed before transcripts, or it was skipped).</summary>
    NotYet,

    /// <summary>The last transcription failed.</summary>
    Failed,

    /// <summary>No library is open or the item is gone.</summary>
    None,
}

/// <summary>
/// The Transcript tab's content.
/// </summary>
/// <param name="State">Which page the tab shows.</param>
/// <param name="Transcript">The stored transcript, whatever its kind, or <see langword="null"/> when there is none.</param>
public sealed record ItemTranscriptView(TranscriptTabState State, ItemTranscript? Transcript = null)
{
    /// <summary>
    /// Gets the view for a library that isn't open.
    /// </summary>
    public static ItemTranscriptView Empty { get; } = new(TranscriptTabState.None);
}

/// <summary>
/// Handles <see cref="GetItemTranscriptQuery"/>.
/// </summary>
/// <param name="session">The library session.</param>
/// <param name="registry">The provider registry, for the speech model.</param>
/// <param name="capabilities">Tells whether FFmpeg was found.</param>
public sealed class GetItemTranscriptQueryHandler(ILibrarySession session, IAiProviderRegistry registry, ICapabilityService capabilities)
    : IRequestHandler<GetItemTranscriptQuery, ItemTranscriptView>
{
    /// <inheritdoc />
    public async Task<ItemTranscriptView> Handle(GetItemTranscriptQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } open)
        {
            return ItemTranscriptView.Empty;
        }

        // A stored result is shown whatever the setup is now: it was made, and it stays readable.
        if (await open.Transcripts.GetAsync(request.ItemId, cancellationToken).ConfigureAwait(false) is { } stored)
        {
            return new ItemTranscriptView(
                stored.Transcript.Kind switch
                {
                    TranscriptKind.NoSpeech => TranscriptTabState.NoSpeech,
                    TranscriptKind.NoAudio => TranscriptTabState.NoAudio,
                    _ => TranscriptTabState.Transcript,
                },
                stored);
        }

        if (!capabilities.Get(KnownCapabilities.VideoAnalysis).IsAvailable)
        {
            return new ItemTranscriptView(TranscriptTabState.FfmpegMissing);
        }

        var transcribing = open.Library.Settings.AnalysisProfile.Find(AnalyzerKeys.Transcript);
        if (transcribing is { Enabled: false })
        {
            return new ItemTranscriptView(TranscriptTabState.SwitchedOff);
        }

        var state = (await open.AnalyzerStates.GetForItemAsync(request.ItemId, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(candidate => candidate.Analyzer == AnalyzerKeys.Transcript);
        if (NoSpeechModel())
        {
            return new ItemTranscriptView(TranscriptTabState.NoModel);
        }

        return new ItemTranscriptView(state is { Status: AnalyzerStatus.Failed } ? TranscriptTabState.Failed : TranscriptTabState.NotYet);
    }

    // No transcription provider at all, or every one waits for its model; a health that wasn't checked counts as fine.
    private bool NoSpeechModel()
    {
        var providers = registry.Providers.OfType<ITranscriptionProvider>().ToList();
        if (providers.Count == 0)
        {
            return true;
        }

        return providers.All(provider => registry.GetLastHealth(provider.Id)?.Health.IsWaitingForModel == true);
    }
}
