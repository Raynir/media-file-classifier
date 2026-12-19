namespace MediaFileClassifier.Infrastructure.Abstractions.Audio;

/// <summary>
/// How <see cref="IAudioExtractor"/> cuts the audio into windows.
/// </summary>
public sealed record AudioExtractionOptions
{
    /// <summary>
    /// Gets the default options: windows of 10 minutes (about 38 MB of samples) overlapping by 5 seconds.
    /// </summary>
    public static AudioExtractionOptions Default { get; } = new();

    /// <summary>
    /// Gets the longest window. A shorter track comes as one window.
    /// </summary>
    public TimeSpan WindowLength { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Gets how much each window repeats of the end of the one before, so speech cut at a window edge is heard whole in
    /// one of them.
    /// </summary>
    public TimeSpan Overlap { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets how long FFmpeg may go without writing any audio before it's stopped as hung.
    /// </summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Checks the options.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(WindowLength, TimeSpan.FromSeconds(1), nameof(WindowLength));
        ArgumentOutOfRangeException.ThrowIfLessThan(Overlap, TimeSpan.Zero, nameof(Overlap));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(Overlap * 2, WindowLength, nameof(Overlap));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(StallTimeout, TimeSpan.Zero, nameof(StallTimeout));
    }
}
