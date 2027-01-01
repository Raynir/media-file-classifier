namespace MediaFileClassifier.Infrastructure.Abstractions.Frames;

/// <summary>
/// How far the frames of one video are read (MFC-1246).
/// </summary>
/// <param name="Read">The positions read so far.</param>
/// <param name="Total">The positions to read.</param>
public sealed record FrameReadProgress(int Read, int Total)
{
    /// <summary>
    /// The progress page shows it for a video with more frames than this.
    /// </summary>
    public const int ShownAbove = 64;
}
