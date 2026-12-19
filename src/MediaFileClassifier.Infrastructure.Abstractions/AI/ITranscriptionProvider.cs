using MediaFileClassifier.Infrastructure.Abstractions.Audio;

namespace MediaFileClassifier.Infrastructure.Abstractions.AI;

/// <summary>
/// Transcribes speech in audio (E06-S09-T02).
/// </summary>
/// <remarks>
/// The audio comes as the windows <see cref="IAudioExtractor"/> hands over, never as a file. A long track is several
/// calls; <see cref="TranscriptBuilder"/> joins their transcripts.
/// </remarks>
public interface ITranscriptionProvider : IAiProvider
{
    /// <summary>
    /// Transcribes one window of audio.
    /// </summary>
    /// <param name="audio">The audio. Its samples are read only during the call.</param>
    /// <param name="options">The language to expect, if known.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The transcript, possibly empty, with segment times from the start of the media (the window's start
    /// added).</returns>
    /// <exception cref="AiProviderException">The call failed, e.g. <see cref="AiFailureKind.ModelMissing"/>.</exception>
    Task<AiOutput<Transcript>> TranscribeAsync(AudioWindow audio, TranscriptionOptions options, CancellationToken cancellationToken);
}
