using MediaFileClassifier.Domain.Analysis;

namespace MediaFileClassifier.Domain.Transcripts;

/// <summary>
/// A video's transcript with its segments, as one transcription stores it (E06-S09-T04).
/// </summary>
public sealed record ItemTranscript
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ItemTranscript"/> class.
    /// </summary>
    /// <param name="transcript">The transcript.</param>
    /// <param name="segments">Its segments, numbered from 0 in order; only speech has any.</param>
    public ItemTranscript(Transcript transcript, IReadOnlyList<TranscriptSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        ArgumentNullException.ThrowIfNull(segments);
        if (transcript.Kind == TranscriptKind.Speech ? segments.Count == 0 : segments.Count > 0)
        {
            throw new ArgumentException("Speech has segments, and only speech has.", nameof(segments));
        }

        for (var i = 0; i < segments.Count; i++)
        {
            if (segments[i] is null || segments[i].ItemId != transcript.ItemId || segments[i].SegmentIndex != i)
            {
                throw new ArgumentException($"Segment {i} must be the transcript's item's segment {i}.", nameof(segments));
            }
        }

        Transcript = transcript;
        Segments = segments;
    }

    public Transcript Transcript { get; }

    public IReadOnlyList<TranscriptSegment> Segments { get; }

    /// <summary>
    /// Gets the full text: the segments' texts, one per line.
    /// </summary>
    public string Text => string.Join('\n', Segments.Select(segment => segment.Text));

    /// <summary>
    /// Creates the transcript a run found.
    /// </summary>
    /// <param name="run">The transcription run.</param>
    /// <param name="kind">What it found.</param>
    /// <param name="language">The spoken language, for speech.</param>
    /// <param name="segments">The timed texts, in order; empty unless speech.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The transcript.</returns>
    public static ItemTranscript For(
        AnalysisRun run,
        TranscriptKind kind,
        string? language,
        IReadOnlyList<(TimeSpan Start, TimeSpan End, string Text)> segments,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(segments);

        return new ItemTranscript(
            new Transcript(run.ItemId, run.Id, kind, language, now),
            [.. segments.Select((segment, index) => new TranscriptSegment(run.ItemId, index, segment.Start, segment.End, segment.Text))]);
    }
}
