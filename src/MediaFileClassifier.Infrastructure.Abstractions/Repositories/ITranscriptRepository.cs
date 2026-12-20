using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Transcripts;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// Reads video transcripts (E06-S09-T04). They're written with their run, by
/// <see cref="IAnalyzerStateRepository.ApplyRunAsync"/>.
/// </summary>
public interface ITranscriptRepository
{
    /// <summary>
    /// Reads a video's transcript with its segments, for the Transcript tab.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The transcript, or <see langword="null"/> if the item wasn't transcribed.</returns>
    Task<ItemTranscript?> GetAsync(Id<MediaItem> itemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the transcript segment of each item that best matches a keyword search (DNEW-9): the words match as the
    /// search matches them (prefixes, Russian stems), any of them, ranked by BM25, so a hit on an item's transcript
    /// names the moment to jump to.
    /// </summary>
    /// <param name="itemIds">The items, e.g. a page of hits.</param>
    /// <param name="terms">The search words.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The best segment of each item with a matching one; items without are left out.</returns>
    Task<IReadOnlyDictionary<Id<MediaItem>, TranscriptSegmentMatch>> FindMatchingSegmentsAsync(
        IReadOnlyCollection<Id<MediaItem>> itemIds,
        IReadOnlyList<string> terms,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Tells which of some items have a transcript row, whatever its kind (E06-S09-T05).
    /// </summary>
    /// <param name="itemIds">The items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items that have a transcript.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> FilterTranscribedAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// The transcript segment that best matched a search.
/// </summary>
/// <param name="SegmentIndex">The segment's place in the transcript, from 0.</param>
/// <param name="Start">Its start, from the beginning of the video.</param>
/// <param name="End">Its end.</param>
public sealed record TranscriptSegmentMatch(int SegmentIndex, TimeSpan Start, TimeSpan End);
