using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Images;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;

namespace MediaFileClassifier.Infrastructure.Media.Formats;

/// <summary>
/// RAW camera files, as one format: Canon CR2 and CR3, Nikon NEF, Sony ARW, Fujifilm RAF and Adobe DNG (E03-S08-T05).
/// Their embedded JPEG stands for the picture (D1031).
/// </summary>
/// <param name="metadataExtractor">Reads the metadata.</param>
/// <param name="thumbnailGenerator">Makes the thumbnails.</param>
public sealed class RawFormatHandler(ImageMetadataExtractor metadataExtractor, ImageThumbnailer thumbnailGenerator) : IMediaFormatHandler
{
    /// <inheritdoc/>
    public string FormatId => "raw";

    /// <inheritdoc/>
    public string MimeType => "image/x-dcraw";

    /// <inheritdoc/>
    public IReadOnlyList<string> Extensions { get; } = [".cr2", ".cr3", ".nef", ".arw", ".dng", ".raf"];

    /// <inheritdoc/>
    public IMediaMetadataExtractor MetadataExtractor => metadataExtractor;

    /// <inheritdoc/>
    public IThumbnailGenerator ThumbnailGenerator => thumbnailGenerator;

    /// <inheritdoc/>
    public int SignatureLength => 16;

    /// <inheritdoc/>
    public bool MatchesSignature(ReadOnlySpan<byte> header) => RawFile.IsCandidate(header);

    /// <inheritdoc/>
    public ValueTask<FormatInspection> InspectAsync(Stream content, CancellationToken cancellationToken)
        => ValueTask.FromResult(FormatInspection.Supported(MediaType.Image));
}
