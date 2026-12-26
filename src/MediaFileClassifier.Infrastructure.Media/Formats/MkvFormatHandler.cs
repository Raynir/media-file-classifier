using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;

namespace MediaFileClassifier.Infrastructure.Media.Formats;

/// <summary>
/// Matroska video. Files without a video track are skipped. WebM, its subset for the web, has its own handler.
/// </summary>
/// <param name="metadataExtractor">Reads the metadata.</param>
/// <param name="thumbnailGenerator">Makes the thumbnails.</param>
public sealed class MkvFormatHandler(VideoMetadataExtractor metadataExtractor, VideoThumbnailer thumbnailGenerator) : IMediaFormatHandler
{
    /// <inheritdoc />
    public string FormatId => "mkv";

    /// <inheritdoc />
    public string MimeType => "video/x-matroska";

    /// <inheritdoc />
    public IReadOnlyList<string> Extensions { get; } = [".mkv"];

    /// <inheritdoc />
    public IMediaMetadataExtractor MetadataExtractor => metadataExtractor;

    /// <inheritdoc />
    public IThumbnailGenerator ThumbnailGenerator => thumbnailGenerator;

    /// <inheritdoc />
    public int SignatureLength => MatroskaStructure.HeaderLength;

    /// <inheritdoc />
    public bool MatchesSignature(ReadOnlySpan<byte> header)
        => MatroskaStructure.ReadDocType(header) is "matroska";

    /// <inheritdoc />
    public ValueTask<FormatInspection> InspectAsync(Stream content, CancellationToken cancellationToken)
        => MatroskaStructure.InspectAsync(content, cancellationToken);
}
