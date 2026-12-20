namespace MediaFileClassifier.Infrastructure.Abstractions.Audio;

/// <summary>
/// A stretch of an item's audio: 16 kHz mono samples between -1 and 1.
/// </summary>
/// <param name="Index">Position among the item's windows, from 0.</param>
/// <param name="Start">Where the window starts in the media.</param>
/// <param name="Samples">The samples, at <see cref="AudioFormat.SampleRate"/>. Valid only during the callback that
/// receives the window: the buffer is reused for the next one.</param>
/// <param name="IsLast">Whether this is the item's last window.</param>
public sealed record AudioWindow(int Index, TimeSpan Start, ReadOnlyMemory<float> Samples, bool IsLast)
{
    /// <summary>
    /// Gets how long the window is.
    /// </summary>
    public TimeSpan Duration => AudioFormat.ToTime(Samples.Length);

    /// <summary>
    /// Gets where the window ends in the media.
    /// </summary>
    public TimeSpan End => Start + Duration;
}
