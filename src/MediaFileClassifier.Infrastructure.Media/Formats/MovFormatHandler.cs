using System.Buffers.Binary;
using System.Text;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;

namespace MediaFileClassifier.Infrastructure.Media.Formats;

/// <summary>
/// QuickTime movies, the format of iPhones and many cameras. Its structure is the one MP4 grew out of, so
/// <see cref="Mp4Structure"/> reads both. The video of a Live Photo is left out of the library: it belongs to its picture
/// and is recognised by Apple's content identifier, which ordinary iPhone videos don't have.
/// </summary>
/// <param name="metadataExtractor">Reads the metadata.</param>
/// <param name="thumbnailGenerator">Makes the thumbnails.</param>
public sealed class MovFormatHandler(VideoMetadataExtractor metadataExtractor, VideoThumbnailer thumbnailGenerator) : IMediaFormatHandler
{
    /// <summary>
    /// Boxes that start a QuickTime movie from before the <c>ftyp</c> box existed.
    /// </summary>
    private static readonly string[] LeadingBoxes = ["moov", "mdat", "wide", "free", "skip", "pnot"];

    /// <inheritdoc />
    public string FormatId => "mov";

    /// <inheritdoc />
    public string MimeType => "video/quicktime";

    /// <inheritdoc />
    public IReadOnlyList<string> Extensions { get; } = [".mov"];

    /// <inheritdoc />
    public IMediaMetadataExtractor MetadataExtractor => metadataExtractor;

    /// <inheritdoc />
    public IThumbnailGenerator ThumbnailGenerator => thumbnailGenerator;

    /// <inheritdoc />
    public int SignatureLength => 12;

    /// <inheritdoc />
    public bool MatchesSignature(ReadOnlySpan<byte> header)
        => HasQuickTimeBrand(header) || StartsWithMovieBox(header);

    /// <inheritdoc />
    public async ValueTask<FormatInspection> InspectAsync(Stream content, CancellationToken cancellationToken)
    {
        var summary = await Mp4Structure.ReadAsync(content, cancellationToken);
        if (summary.Tracks is null)
        {
            return FormatInspection.Rejected(new(MediaFormatIssues.DamagedFile, summary.Problem));
        }

        if (!summary.Tracks.Any(track => track.HandlerType == "vide"))
        {
            return FormatInspection.Rejected(new(MediaFormatIssues.NoVideoTrack));
        }

        return summary.HasContentIdentifier
            ? FormatInspection.Rejected(new(MediaFormatIssues.LivePhotoVideo))
            : FormatInspection.Supported(MediaType.Video);
    }

    /// <summary>
    /// Checks for an <c>ftyp</c> box with QuickTime's major brand.
    /// </summary>
    /// <param name="header">The first bytes of the file.</param>
    /// <returns><see langword="true"/> for a QuickTime movie.</returns>
    internal static bool HasQuickTimeBrand(ReadOnlySpan<byte> header)
        => header.Length >= 12 && header[4..12].SequenceEqual("ftypqt  "u8);

    private static bool StartsWithMovieBox(ReadOnlySpan<byte> header)
    {
        if (header.Length < 8)
        {
            return false;
        }

        // 0 means "to the end of the file" and 1 "a 64-bit size follows"; other sizes include the 8 bytes of the header.
        var size = BinaryPrimitives.ReadUInt32BigEndian(header);
        return size is 0 or 1 or >= 8 && LeadingBoxes.Contains(Encoding.Latin1.GetString(header[4..8]));
    }
}
