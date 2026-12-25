using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;

namespace MediaFileClassifier.Infrastructure.Media.Formats;

/// <summary>
/// WebM video: Matroska limited to the web's codecs, told apart by the document type. Files without a video track are
/// skipped.
/// </summary>
/// <param name="metadataExtractor">Reads the metadata.</param>
/// <param name="thumbnailGenerator">Makes the thumbnails.</param>
public sealed class WebMFormatHandler(VideoMetadataExtractor metadataExtractor, VideoThumbnailer thumbnailGenerator) : IMediaFormatHandler
{
    /// <inheritdoc />
    public string FormatId => "webm";

    /// <inheritdoc />
    public string MimeType => "video/webm";

    /// <inheritdoc />
    public IReadOnlyList<string> Extensions { get; } = [".webm"];

    /// <inheritdoc />
    public IMediaMetadataExtractor MetadataExtractor => metadataExtractor;

    /// <inheritdoc />
    public IThumbnailGenerator ThumbnailGenerator => thumbnailGenerator;

    /// <inheritdoc />
    public int SignatureLength => MatroskaStructure.HeaderLength;

    /// <inheritdoc />
    public bool MatchesSignature(ReadOnlySpan<byte> header)
        => MatroskaStructure.ReadDocType(header) is "webm";

    /// <inheritdoc />
    public ValueTask<FormatInspection> InspectAsync(Stream content, CancellationToken cancellationToken)
        => MatroskaStructure.InspectAsync(content, cancellationToken);
}
