using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Import;
using MediaFileClassifier.UseCases.Import.Stages;
using MediaFileClassifier.UseCases.Libraries;

namespace MediaFileClassifier.UseCases.Maintenance;

/// <summary>
/// Redoes one item that was imported while its decoder was missing: reads its technical metadata and makes its
/// thumbnails again, replaces the stored metadata (which clears the warnings about the decoder), and hands a waiting
/// (Pending) item to automatic analysis. The item's status, review and user values stay. An item without the warnings,
/// or one the decoder still can't read, is left as it is, so running it twice does nothing the second time.
/// </summary>
/// <param name="files">Reads the file.</param>
/// <param name="formats">Detects the file's format.</param>
/// <param name="thumbnails">Makes and stores the thumbnails.</param>
/// <param name="services">Finds the automatic-analysis batcher when it is needed: it depends on the library session, which depends on the job system that creates this stage.</param>
public abstract class RedoItemStage(IMediaFileSource files, IMediaFormatRegistry formats, IThumbnailCache thumbnails, IServiceProvider services) : IStageHandler
{
    /// <inheritdoc />
    public abstract string Stage { get; }

    /// <inheritdoc />
    public ResourcePool Pool => ResourcePool.Cpu;

    /// <summary>
    /// Gets the kind of items the stage redoes.
    /// </summary>
    protected abstract MediaType Kind { get; }

    /// <inheritdoc />
    public async Task HandleAsync(WorkItemContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var itemId = context.WorkItem.ItemId ?? throw new InvalidOperationException($"A {Stage} work item needs an item.");
        var library = context.Library;
        var item = await library.Items.GetAsync(itemId, cancellationToken).ConfigureAwait(false);
        if (item is null || item.MediaType != Kind || !MaintenanceJobs.HasThumbnails(item.Status))
        {
            return;
        }

        // Redone already, e.g. the job ran again after a restart.
        var stored = await library.Items.GetTechnicalMetadataAsync(itemId, cancellationToken).ConfigureAwait(false);
        if (stored is null || !stored.Warnings.Any(IsDecoderMissing))
        {
            return;
        }

        var folder = await library.Folders.GetAsync(item.FolderId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The item's folder isn't in the library.");

        // Offline: the work is parked and runs again when the folder is back (D188).
        OfflineFolders.ThrowIfOffline(folder);
        var location = ItemStage.GetLocation(folder, item);
        MediaFormatDetection format;
        var stream = await files.OpenReadAsync(location, cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            format = await formats.DetectAsync(stream, item.Path.Value, cancellationToken).ConfigureAwait(false);
        }

        if (!format.IsSupported)
        {
            throw new MediaFileException($"The file isn't a supported media file: {format.Rejection}.");
        }

        var content = new MediaContent(item.Id, item.FileModifiedAt, token => files.OpenReadAsync(location, token))
        {
            LocalPath = ItemStage.GetLocalPath(folder, item),
        };
        var metadata = await format.Handler!.MetadataExtractor.ExtractAsync(content, format, cancellationToken).ConfigureAwait(false);
        if (metadata.Warnings.Any(IsDecoderMissing))
        {
            // The decoder is still missing: nothing to redo yet.
            return;
        }

        var thumbnail = await thumbnails.GenerateAsync(library.Layout, content, format, metadata, cancellationToken).ConfigureAwait(false);
        if (thumbnail.Warnings.Any(IsDecoderMissing))
        {
            return;
        }

        metadata = metadata with { Warnings = [.. metadata.Warnings, .. thumbnail.Warnings] };
        await CompleteAsync(library, item, location, cancellationToken).ConfigureAwait(false);
        await library.Items.ReplaceTechnicalMetadataAsync(metadata, cancellationToken).ConfigureAwait(false);

        // A Pending item waited for the decoder to be analyzed; the batcher queues it unless automatic analysis is off, in
        // which case "Analyze pending items" picks it up. With the embedding turned off, the item is Indexed already
        // although its other analyzers still wait.
        var states = await library.AnalyzerStates.GetForItemAsync(itemId, cancellationToken).ConfigureAwait(false);
        if (item.Status == MediaItemStatus.Pending || states.Any(state => state.ReasonCode == AnalyzerReasons.DecoderUnavailable))
        {
            ((AutoAnalyzeBatcher)services.GetService(typeof(AutoAnalyzeBatcher))!).Add(context.Scheduler, item.Id);
        }
    }

    /// <summary>
    /// Tells whether a warning says that the decoder was missing.
    /// </summary>
    /// <param name="warning">The warning.</param>
    /// <returns><c>true</c> if the item is to be redone.</returns>
    protected abstract bool IsDecoderMissing(ExtractionWarning warning);

    /// <summary>
    /// Redoes what else needed the decoder, before the warnings are cleared.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="item">The item.</param>
    /// <param name="location">Where its file is.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when it's done.</returns>
    protected virtual Task CompleteAsync(IOpenLibrary library, MediaItem item, FileLocation location, CancellationToken cancellationToken) => Task.CompletedTask;
}
