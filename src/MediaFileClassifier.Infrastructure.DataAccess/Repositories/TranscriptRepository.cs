using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Search;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Reads <see cref="Transcript"/> and <see cref="TranscriptSegment"/> rows (E06-S09-T04). They're written by
/// <see cref="AnalyzerStateRepository"/> with their run, through <see cref="TranscriptSegmentIndex"/>.
/// </summary>
/// <param name="connections">Connection factory of the library.</param>
internal sealed class TranscriptRepository(LibraryConnectionFactory connections) : ITranscriptRepository
{
    /// <inheritdoc />
    public Task<ItemTranscript?> GetAsync(Id<MediaItem> itemId, CancellationToken cancellationToken = default) =>
        connections.ReadAsync(
            async (db, token) =>
            {
                // One snapshot, so the segments belong to the transcript read.
                await using var snapshot = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var transcript = await db.Transcripts.AsNoTracking().FirstOrDefaultAsync(row => row.ItemId == itemId, token).ConfigureAwait(false);
                if (transcript is null)
                {
                    return null;
                }

                var segments = await db.TranscriptSegments.AsNoTracking()
                    .Where(segment => segment.ItemId == itemId)
                    .OrderBy(segment => segment.SegmentIndex)
                    .ToListAsync(token).ConfigureAwait(false);
                return new ItemTranscript(transcript, segments);
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Id<MediaItem>, TranscriptSegmentMatch>> FindMatchingSegmentsAsync(
        IReadOnlyCollection<Id<MediaItem>> itemIds,
        IReadOnlyList<string> terms,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        ArgumentNullException.ThrowIfNull(terms);

        return connections.ReadAsync(
            (db, token) => TranscriptSegmentIndex.FindBestAsync(db, itemIds, terms, token),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Id<MediaItem>>> FilterTranscribedAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        return connections.ReadAsync(
            async (db, token) =>
            {
                // Chunks keep each query under SQLite's variable limit.
                var found = new List<Id<MediaItem>>();
                foreach (var chunk in itemIds.Distinct().Chunk(500))
                {
                    found.AddRange(await db.Transcripts.AsNoTracking()
                        .Where(row => chunk.Contains(row.ItemId))
                        .Select(row => row.ItemId)
                        .ToListAsync(token).ConfigureAwait(false));
                }

                return (IReadOnlyList<Id<MediaItem>>)found;
            },
            cancellationToken);
    }
}
