using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;

namespace MediaFileClassifier.Infrastructure.Media.Formats;

/// <summary>
/// HEIC and HEIF images, as iPhones and many cameras store them (E03-S08-T01). A file with several pictures or an
/// image sequence counts as a still image of its main picture.
/// </summary>
/// <param name="metadataExtractor">Reads the metadata.</param>
/// <param name="thumbnailGenerator">Makes the thumbnails.</param>
public sealed class HeicFormatHandler(ImageMetadataExtractor metadataExtractor, ImageThumbnailer thumbnailGenerator) : IMediaFormatHandler
{
    /// <inheritdoc/>
    public string FormatId => "heic";

    /// <inheritdoc/>
    public string MimeType => "image/heic";

    /// <inheritdoc/>
    public IReadOnlyList<string> Extensions { get; } = [".heic", ".heif", ".hif", ".heics", ".heifs"];

    /// <inheritdoc/>
    public IMediaMetadataExtractor MetadataExtractor => metadataExtractor;

    /// <inheritdoc/>
    public IThumbnailGenerator ThumbnailGenerator => thumbnailGenerator;

    /// <inheritdoc/>
    public int SignatureLength => HeifBrands.HeaderLength;

    /// <inheritdoc/>
    public bool MatchesSignature(ReadOnlySpan<byte> header) => HeifBrands.Detect(header) is PlatformImageFormat.Heic;

    /// <inheritdoc/>
    public ValueTask<FormatInspection> InspectAsync(Stream content, CancellationToken cancellationToken)
        => ValueTask.FromResult(FormatInspection.Supported(MediaType.Image));
}
