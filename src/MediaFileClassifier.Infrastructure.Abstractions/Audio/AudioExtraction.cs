namespace MediaFileClassifier.Infrastructure.Abstractions.Audio;

/// <summary>
/// How reading an item's audio ended (E06-S09-T01).
/// </summary>
/// <param name="Status">The outcome.</param>
/// <param name="Duration">How much audio was read.</param>
/// <param name="Detail">For <see cref="AudioExtractionStatus.Failed"/>, the error; otherwise <see langword="null"/>.</param>
public sealed record AudioExtraction(AudioExtractionStatus Status, TimeSpan Duration, string? Detail = null)
{
    /// <summary>
    /// Gets the result for a file without audio.
    /// </summary>
    public static AudioExtraction NoAudio { get; } = new(AudioExtractionStatus.NoAudio, TimeSpan.Zero);

    /// <summary>
    /// Gets the result when FFmpeg isn't installed.
    /// </summary>
    public static AudioExtraction FfmpegUnavailable { get; } = new(AudioExtractionStatus.FfmpegUnavailable, TimeSpan.Zero);

    /// <summary>
    /// Creates a failed result.
    /// </summary>
    /// <param name="detail">Why.</param>
    /// <returns>The result.</returns>
    public static AudioExtraction Failed(string detail) => new(AudioExtractionStatus.Failed, TimeSpan.Zero, detail);
}
