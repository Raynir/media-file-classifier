using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;

namespace MediaFileClassifier.Infrastructure.Abstractions.Audio;

/// <summary>
/// Reads the audio track of a video as 16 kHz mono PCM, for transcription (E06-S09-T01).
/// </summary>
/// <remarks>
/// FFmpeg decodes the first audio track and writes it to a pipe, never to a temporary file. The audio arrives in
/// windows of <see cref="AudioExtractionOptions.WindowLength"/>, each overlapping the one before by
/// <see cref="AudioExtractionOptions.Overlap"/>, so memory stays bounded however long the video is. FFmpeg isn't
/// bundled (D827): without it the result is <see cref="AudioExtractionStatus.FfmpegUnavailable"/>, which a later
/// attempt can fix. CPU- and process-bound, so call it from a background worker.
/// </remarks>
public interface IAudioExtractor
{
    /// <summary>
    /// Reads an item's audio and hands it over window by window.
    /// </summary>
    /// <param name="content">The file.</param>
    /// <param name="metadata">The item's technical metadata, when read: <see cref="TechnicalMetadata.HasAudio"/> false
    /// answers <see cref="AudioExtractionStatus.NoAudio"/> without starting FFmpeg.</param>
    /// <param name="options">How to cut the windows.</param>
    /// <param name="onWindow">Called for each window in time order, before the next is read. The samples are valid only
    /// until the call's task completes.</param>
    /// <param name="cancellationToken">Cancellation token. Cancelling stops FFmpeg.</param>
    /// <returns>How it ended. Doesn't throw for a file without audio or an unreadable file; an exception thrown by
    /// <paramref name="onWindow"/> stops FFmpeg and is rethrown.</returns>
    Task<AudioExtraction> ExtractAsync(
        MediaContent content,
        TechnicalMetadata? metadata,
        AudioExtractionOptions options,
        Func<AudioWindow, CancellationToken, Task> onWindow,
        CancellationToken cancellationToken);
}
