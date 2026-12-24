using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Images;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;

namespace MediaFileClassifier.Infrastructure.Media.Formats;

/// <summary>
/// TIFF images, BigTIFF included. A file with several pages counts as a still image of its first page (E03-S08-T04).
/// </summary>
/// <param name="metadataExtractor">Reads the metadata.</param>
/// <param name="thumbnailGenerator">Makes the thumbnails.</param>
public sealed class TiffFormatHandler(ImageMetadataExtractor metadataExtractor, ImageThumbnailer thumbnailGenerator) : IMediaFormatHandler
{
    /// <inheritdoc/>
    public string FormatId => "tiff";

    /// <inheritdoc/>
    public string MimeType => "image/tiff";

    /// <inheritdoc/>
    public IReadOnlyList<string> Extensions { get; } = [".tif", ".tiff"];

    /// <inheritdoc/>
    public IMediaMetadataExtractor MetadataExtractor => metadataExtractor;

    /// <inheritdoc/>
    public IThumbnailGenerator ThumbnailGenerator => thumbnailGenerator;

    /// <inheritdoc/>
    public int SignatureLength => 4;

    /// <inheritdoc/>
    public bool MatchesSignature(ReadOnlySpan<byte> header)
        => TiffImageDecoder.IsTiff(header);

    /// <inheritdoc/>
    public ValueTask<FormatInspection> InspectAsync(Stream content, CancellationToken cancellationToken)
        => ValueTask.FromResult(FormatInspection.Supported(MediaType.Image));
}
