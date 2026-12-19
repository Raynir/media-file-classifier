using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Domain.Transcripts;

/// <summary>
/// One timed part of a video's transcript (E06-S09-T04), indexed for search on its own so a hit can name the moment
/// that matched.
/// </summary>
public sealed class TranscriptSegment
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TranscriptSegment"/> class.
    /// </summary>
    /// <param name="itemId">The video.</param>
    /// <param name="segmentIndex">The segment's place in the transcript, from 0.</param>
    /// <param name="start">Start, from the beginning of the video.</param>
    /// <param name="end">End, from the beginning of the video; not before the start.</param>
    /// <param name="text">What was said.</param>
    public TranscriptSegment(Id<MediaItem> itemId, int segmentIndex, TimeSpan start, TimeSpan end, string text)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(segmentIndex);
        ArgumentOutOfRangeException.ThrowIfLessThan(start, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(end, start);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        ItemId = itemId;
        SegmentIndex = segmentIndex;
        Start = start;
        End = end;
        Text = text;
    }

    public Id<MediaItem> ItemId { get; }

    public int SegmentIndex { get; }

    public TimeSpan Start { get; }

    public TimeSpan End { get; }

    public string Text { get; }
}
