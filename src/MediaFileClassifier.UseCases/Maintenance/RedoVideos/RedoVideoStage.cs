using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;

namespace MediaFileClassifier.UseCases.Maintenance.RedoVideos;

/// <summary>
/// Redoes one video that was imported while FFmpeg was missing (MFC-1157, D068, D128). Only the metadata row is written.
/// </summary>
/// <param name="files">Reads the file.</param>
/// <param name="formats">Detects the file's format.</param>
/// <param name="thumbnails">Makes and stores the thumbnails.</param>
/// <param name="services">Finds the automatic-analysis batcher.</param>
public sealed class RedoVideoStage(IMediaFileSource files, IMediaFormatRegistry formats, IThumbnailCache thumbnails, IServiceProvider services)
    : RedoItemStage(files, formats, thumbnails, services)
{
    /// <inheritdoc />
    public override string Stage => MaintenanceJobs.VideoRedoStage;

    /// <inheritdoc />
    protected override MediaType Kind => MediaType.Video;

    /// <summary>
    /// Tells whether a warning marks a video as imported without FFmpeg.
    /// </summary>
    /// <param name="warning">The warning.</param>
    /// <returns><c>true</c> for the FFmpeg-unavailable warnings.</returns>
    public static bool IsFfmpegMissing(ExtractionWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);

        return warning.Code is ThumbnailWarnings.ThumbnailFfmpegUnavailable or MetadataWarnings.FfmpegUnavailable;
    }

    /// <inheritdoc />
    protected override bool IsDecoderMissing(ExtractionWarning warning) => IsFfmpegMissing(warning);
}
