using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Infrastructure.Media.Formats;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Decodes the main picture of a HEIC or AVIF file with the operating system's codec (D1030). The codec turns and crops
/// the picture itself, so the result is always upright, and the item's stored orientation is always normal.
/// </summary>
/// <param name="codec">The operating system's codec.</param>
/// <param name="format">The format.</param>
/// <param name="capability">The format's capability.</param>
/// <param name="maxPixels">The most pixels a picture may have.</param>
public abstract class PlatformImageDecoder(IPlatformImageCodec codec, PlatformImageFormat format, CapabilityDefinition capability, long maxPixels)
    : IImageFormatDecoder
{
    /// <inheritdoc/>
    public CapabilityDefinition Capability => capability;

    /// <inheritdoc/>
    public CapabilityReason? UnavailableReason => codec.GetUnavailableReason(format);

    /// <inheritdoc/>
    public bool Matches(ReadOnlySpan<byte> header) => HeifBrands.Detect(header) == format;

    /// <inheritdoc/>
    public byte[] Decode(Stream content, bool upright, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (HeifStructure.ReadSize(content) is { } claimed)
        {
            ThrowIfTooLarge(claimed.Width, claimed.Height);
        }

        content.Position = 0;
        using var image = codec.Open(content, cancellationToken);
        ThrowIfTooLarge(image.Width, image.Height);
        return LargePictures.Convert(
            (long)image.Width * image.Height,
            () =>
            {
                var file = new BmpImage(image.Width, image.Height, hasAlpha: false);
                file.WritePicture(image.ReadPixels(cancellationToken));
                return file.ToFile(Domain.Metadata.ImageOrientation.Normal);
            },
            cancellationToken);
    }

    private void ThrowIfTooLarge(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException("The picture has no size.");
        }

        if ((long)width * height > maxPixels)
        {
            throw new InvalidDataException($"The picture is too large: {width} x {height} pixels.");
        }
    }
}
