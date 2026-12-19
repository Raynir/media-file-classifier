namespace MediaFileClassifier.Infrastructure.Abstractions.Audio;

/// <summary>
/// Finds where people speak in audio (voice activity detection, E06-S09-T03), so music, noise and silence aren't sent to
/// the transcriber, which would make up text for them.
/// </summary>
public interface ISpeechDetector
{
    /// <summary>
    /// Finds the speech in one window of audio.
    /// </summary>
    /// <param name="window">The audio; its samples are only read during the call.</param>
    /// <param name="cancellationToken">Stops the detection.</param>
    /// <returns>The stretches with speech, in order and timed from the start of the media; empty when there is none.</returns>
    Task<IReadOnlyList<SpeechSpan>> DetectAsync(AudioWindow window, CancellationToken cancellationToken);
}
