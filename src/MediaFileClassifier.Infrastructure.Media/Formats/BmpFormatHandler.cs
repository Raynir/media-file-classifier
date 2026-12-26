using System.Buffers.Binary;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;

namespace MediaFileClassifier.Infrastructure.Media.Formats;

/// <summary>
/// Windows and OS/2 bitmaps. "BM" alone is too common a beginning, so the size of the header that follows is checked too.
/// </summary>
/// <param name="metadataExtractor">Reads the metadata.</param>
/// <param name="thumbnailGenerator">Makes the thumbnails.</param>
public sealed class BmpFormatHandler(ImageMetadataExtractor metadataExtractor, ImageThumbnailer thumbnailGenerator) : IMediaFormatHandler
{
    /// <inheritdoc/>
    public string FormatId => "bmp";

    /// <inheritdoc/>
    public string MimeType => "image/bmp";

    /// <inheritdoc/>
    public IReadOnlyList<string> Extensions { get; } = [".bmp", ".dib"];

    /// <inheritdoc/>
    public IMediaMetadataExtractor MetadataExtractor => metadataExtractor;

    /// <inheritdoc/>
    public IThumbnailGenerator ThumbnailGenerator => thumbnailGenerator;

    /// <inheritdoc/>
    public int SignatureLength => 18;

    /// <inheritdoc/>
    public bool MatchesSignature(ReadOnlySpan<byte> header)
        => header.Length >= 18
            && header.StartsWith("BM"u8)
            && BinaryPrimitives.ReadUInt32LittleEndian(header[14..]) is 12 or 16 or 40 or 52 or 56 or 64 or 108 or 124;

    /// <inheritdoc/>
    public ValueTask<FormatInspection> InspectAsync(Stream content, CancellationToken cancellationToken)
        => ValueTask.FromResult(FormatInspection.Supported(MediaType.Image));
}
