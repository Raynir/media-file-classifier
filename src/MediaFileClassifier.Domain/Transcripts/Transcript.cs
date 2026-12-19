using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Domain.Transcripts;

/// <summary>
/// The transcript of one video (E06-S09-T04): what its last transcription found. One per transcribed video, replaced
/// by every transcription and deleted with the item. Its segments are <see cref="TranscriptSegment"/> rows; the full
/// text is also the run's <c>Transcript</c> field value, which search and provenance use.
/// </summary>
public sealed class Transcript
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Transcript"/> class.
    /// </summary>
    /// <param name="itemId">The video.</param>
    /// <param name="runId">The transcription run. Not a foreign key, since runs are pruned and rewritten.</param>
    /// <param name="kind">What the transcription found.</param>
    /// <param name="language">The spoken language as an ISO 639-1 code, if known; only for speech.</param>
    /// <param name="createdAt">When the transcript was stored.</param>
    public Transcript(Id<MediaItem> itemId, Id<AnalysisRun> runId, TranscriptKind kind, string? language, DateTimeOffset createdAt)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown transcript kind.");
        }

        ItemId = itemId;
        RunId = runId;
        Kind = kind;
        Language = kind == TranscriptKind.Speech && !string.IsNullOrWhiteSpace(language) ? language : null;
        CreatedAt = createdAt;
    }

    public Id<MediaItem> ItemId { get; }

    public Id<AnalysisRun> RunId { get; }

    public TranscriptKind Kind { get; }

    public string? Language { get; }

    public DateTimeOffset CreatedAt { get; }
}
