using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Pairs;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Rescan.RemoveMissingItems;

/// <summary>
/// Removes every Missing item from the library (E02-S04-T04): the item with its metadata, tags, embeddings and
/// thumbnails goes, and nothing on disk is touched. An item whose file came back before the write stays.
/// </summary>
public sealed record RemoveMissingItemsCommand : IRequest<int>;

/// <summary>
/// Handles <see cref="RemoveMissingItemsCommand"/>, deleting in short batches so other writes get their turn.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="thumbnails">Deletes the thumbnails.</param>
/// <param name="logger">Logger.</param>
/// <param name="pairs">Updates the RAW and JPEG pairs first.</param>
/// <param name="jobs">The background processing of the library.</param>
/// <param name="analysis">Queues the RAW files that are shown again for automatic analysis.</param>
public sealed class RemoveMissingItemsCommandHandler(
    ILibrarySession session,
    IThumbnailCache thumbnails,
    ILogger<RemoveMissingItemsCommandHandler> logger,
    ItemPairUpdater? pairs = null,
    IJobSystem? jobs = null,
    AutoAnalyzeBatcher? analysis = null) : IRequestHandler<RemoveMissingItemsCommand, int>
{
    /// <summary>
    /// Number of items deleted per write.
    /// </summary>
    public const int BatchSize = 500;

    /// <inheritdoc />
    /// <returns>The number of items removed.</returns>
    public async Task<int> Handle(RemoveMissingItemsCommand request, CancellationToken cancellationToken)
    {
        var library = session.Current ?? throw new InvalidOperationException("No library is open.");

        // A RAW file whose picture is missing gets the picture's metadata before that is deleted (E03-S08-T06).
        if (pairs is not null)
        {
            var toAnalyze = new List<Id<MediaItem>>();
            await pairs.UpdateAsync(library, toAnalyze, cancellationToken).ConfigureAwait(false);
            if (analysis is not null && jobs?.Current is { } scheduler && ReferenceEquals(scheduler.Library, library))
            {
                toAnalyze.ForEach(itemId => analysis.Add(scheduler, itemId));
            }
        }

        // Thumbnails first, as removing a folder does: an interrupted removal finds the items left and deletes their
        // thumbnails again, but a thumbnail whose item is gone would never be found. A thumbnail of an item that came
        // back meanwhile is only a cache and is made again.
        var missing = await library.Items.GetByStatusAsync(MediaItemStatus.Missing, null, cancellationToken).ConfigureAwait(false);
        var hidden = missing.Count - await MissingPairs.CountAsync(library, [.. missing.Select(item => item.Id)], cancellationToken).ConfigureAwait(false);
        foreach (var item in missing)
        {
            thumbnails.Invalidate(library.Layout, item.Id);
        }

        var deleted = 0;
        while (true)
        {
            var batch = await library.Items.DeleteMissingAsync(BatchSize, cancellationToken).ConfigureAwait(false);
            if (batch.Count == 0)
            {
                break;
            }

            deleted += batch.Count;
        }

        logger.LogInformation("Removed {Count} missing items from the library", deleted);
        return Math.Max(0, deleted - hidden);
    }
}
