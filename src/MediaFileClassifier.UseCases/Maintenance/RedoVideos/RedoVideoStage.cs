using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Import;
using MediaFileClassifier.UseCases.Import.Stages;
using MediaFileClassifier.UseCases.Libraries;

namespace MediaFileClassifier.UseCases.Maintenance.RedoVideos;

/// <summary>
/// Redoes one video that was imported while FFmpeg was missing (MFC-1157, D068, D128): reads its technical metadata and
/// makes its thumbnails again, replaces the stored metadata (which clears the FFmpeg-unavailable warnings), and hands a
/// waiting (Pending) item to automatic analysis, whose frame sampling now finds FFmpeg. Only the metadata row is
/// written; the item's status, review and user values stay. An item without the warnings, or one FFmpeg still can't
/// read, is left as it is, so running it twice does nothing the second time.
/// </summary>
/// <param name="files">Reads the file.</param>
/// <param name="formats">Detects the file's format.</param>
/// <param name="thumbnails">Makes and stores the thumbnails.</param>
/// <param name="services">Finds the automatic-analysis batcher when it is needed: it depends on the library session, which depends on the job system that creates this stage.</param>
public sealed class RedoVideoStage(IMediaFileSource files, IMediaFormatRegistry formats, IThumbnailCache thumbnails, IServiceProvider services) : IStageHandler
{
    /// <summary>
    /// The warning codes that mark a video as imported without FFmpeg.
    /// </summary>
    public static readonly IReadOnlyList<string> WarningCodes = [ThumbnailWarnings.ThumbnailFfmpegUnavailable, MetadataWarnings.FfmpegUnavailable];

    /// <inheritdoc />
    public string Stage => MaintenanceJobs.VideoRedoStage;

    /// <inheritdoc />
    public ResourcePool Pool => ResourcePool.Cpu;

    /// <inheritdoc />
    public async Task HandleAsync(WorkItemContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var itemId = context.WorkItem.ItemId ?? throw new InvalidOperationException($"A {Stage} work item needs an item.");
        var library = context.Library;
        var item = await library.Items.GetAsync(itemId, cancellationToken).ConfigureAwait(false);
        if (item is null || item.MediaType != MediaType.Video || !MaintenanceJobs.HasThumbnails(item.Status))
        {
            return;
        }

        // Redone already, e.g. the job ran again after a restart.
        var stored = await library.Items.GetTechnicalMetadataAsync(itemId, cancellationToken).ConfigureAwait(false);
        if (stored is null || !stored.Warnings.Any(warning => WarningCodes.Contains(warning.Code)))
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
        if (metadata.Warnings.Any(warning => warning.Code == MetadataWarnings.FfmpegUnavailable))
        {
            // FFmpeg is still missing: nothing to redo yet.
            return;
        }

        var thumbnail = await thumbnails.GenerateAsync(library.Layout, content, format, metadata, cancellationToken).ConfigureAwait(false);
        if (thumbnail.Warnings.Any(warning => warning.Code == ThumbnailWarnings.ThumbnailFfmpegUnavailable))
        {
            return;
        }

        metadata = metadata with { Warnings = [.. metadata.Warnings, .. thumbnail.Warnings] };
        await library.Items.ReplaceTechnicalMetadataAsync(metadata, cancellationToken).ConfigureAwait(false);

        // A Pending video waited for FFmpeg to be analyzed; the batcher queues it unless automatic analysis is off, in
        // which case "Analyze pending items" picks it up.
        if (item.Status == MediaItemStatus.Pending)
        {
            ((AutoAnalyzeBatcher)services.GetService(typeof(AutoAnalyzeBatcher))!).Add(context.Scheduler, item.Id);
        }
    }
}
