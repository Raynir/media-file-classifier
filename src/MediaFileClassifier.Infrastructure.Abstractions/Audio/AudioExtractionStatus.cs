namespace MediaFileClassifier.Infrastructure.Abstractions.Audio;

/// <summary>
/// How reading an item's audio ended.
/// </summary>
public enum AudioExtractionStatus
{
    /// <summary>
    /// The audio was read; at least one window was handed over.
    /// </summary>
    Extracted,

    /// <summary>
    /// The file has no audio track, or its track holds no samples. Not a failure: the item has no speech (E06-S09).
    /// </summary>
    NoAudio,

    /// <summary>
    /// FFmpeg isn't installed (D827, D881), so the audio couldn't be read. Trying again after it's installed reads it.
    /// </summary>
    FfmpegUnavailable,

    /// <summary>
    /// FFmpeg couldn't read the audio, e.g. a damaged file, or it hung. <see cref="AudioExtraction.Detail"/> says why.
    /// </summary>
    Failed,
}
