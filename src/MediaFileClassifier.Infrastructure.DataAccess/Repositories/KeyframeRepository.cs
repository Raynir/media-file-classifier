using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Stores keyframes.
/// </summary>
/// <param name="connections">Connection factory of the library.</param>
/// <param name="writer">Writer of the library.</param>
internal sealed class KeyframeRepository(LibraryConnectionFactory connections, LibraryWriter writer) : IKeyframeRepository
{
    /// <inheritdoc />
    public Task<IReadOnlyList<Keyframe>> GetForItemAsync(Id<MediaItem> itemId, CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<Keyframe>>(
            async (db, token) => await db.Keyframes.Where(keyframe => keyframe.ItemId == itemId).OrderBy(keyframe => keyframe.Index)
                .ToListAsync(token).ConfigureAwait(false),
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<AnalyzedKeyframes>> GetAnalyzedAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<AnalyzedKeyframes>>(
            async (db, token) =>
            {
                var frames = await db.Keyframes.GroupBy(keyframe => keyframe.ItemId)
                    .Select(group => new { ItemId = group.Key, Count = group.Count() })
                    .ToDictionaryAsync(group => group.ItemId, group => group.Count, token).ConfigureAwait(false);
                var states = await db.AnalyzerStates
                    // A failed or skipped run reads no frames worth counting.
                    .Where(state => state.Status == AnalyzerStatus.Done
                        && (state.Analyzer == AnalyzerKeys.Embedding || state.Analyzer == AnalyzerKeys.Ocr))
                    .Select(state => new { state.ItemId, state.UpdatedAt })
                    .ToListAsync(token).ConfigureAwait(false);
                return
                [
                    .. states.Where(state => frames.ContainsKey(state.ItemId))
                        .GroupBy(state => state.ItemId)
                        .Select(group => new AnalyzedKeyframes(group.Key, frames[group.Key], group.Max(state => state.UpdatedAt))),
                ];
            },
            cancellationToken);

    /// <inheritdoc />
    public Task ReplaceAsync(Id<MediaItem> itemId, IReadOnlyList<Keyframe> keyframes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keyframes);
        if (keyframes.Any(keyframe => keyframe.ItemId != itemId))
        {
            throw new ArgumentException($"Every keyframe must belong to item {itemId}.", nameof(keyframes));
        }

        if (keyframes.DistinctBy(keyframe => keyframe.Index).Count() != keyframes.Count)
        {
            throw new ArgumentException("Two keyframes have the same index.", nameof(keyframes));
        }

        return writer.ExecuteAsync(
            async (db, token) =>
            {
                // The database cascades the delete to per-frame embeddings.
                await db.Keyframes.Where(keyframe => keyframe.ItemId == itemId).ExecuteDeleteAsync(token).ConfigureAwait(false);
                db.Keyframes.AddRange(keyframes);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
            },
            cancellationToken);
    }
}
