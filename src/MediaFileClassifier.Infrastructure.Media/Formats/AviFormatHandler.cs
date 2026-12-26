using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;

namespace MediaFileClassifier.Infrastructure.Media.Formats;

/// <summary>
/// AVI video. Files without a video stream are skipped.
/// </summary>
/// <param name="metadataExtractor">Reads the metadata.</param>
/// <param name="thumbnailGenerator">Makes the thumbnails.</param>
public sealed class AviFormatHandler(VideoMetadataExtractor metadataExtractor, VideoThumbnailer thumbnailGenerator) : IMediaFormatHandler
{
    /// <inheritdoc />
    public string FormatId => "avi";

    /// <inheritdoc />
    public string MimeType => "video/x-msvideo";

    /// <inheritdoc />
    public IReadOnlyList<string> Extensions { get; } = [".avi"];

    /// <inheritdoc />
    public IMediaMetadataExtractor MetadataExtractor => metadataExtractor;

    /// <inheritdoc />
    public IThumbnailGenerator ThumbnailGenerator => thumbnailGenerator;

    /// <inheritdoc />
    public int SignatureLength => 12;

    /// <inheritdoc />
    public bool MatchesSignature(ReadOnlySpan<byte> header)
        => header.Length >= 12 && header.StartsWith("RIFF"u8) && header[8..12].SequenceEqual("AVI "u8);

    /// <inheritdoc />
    public async ValueTask<FormatInspection> InspectAsync(Stream content, CancellationToken cancellationToken)
        => await AviStructure.HasVideoStreamAsync(content, cancellationToken) switch
        {
            true => FormatInspection.Supported(MediaType.Video),
            false => FormatInspection.Rejected(new(MediaFormatIssues.NoVideoTrack)),
            null => FormatInspection.Rejected(new(MediaFormatIssues.DamagedFile, "no stream headers")),
        };
}
