using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Gives a RAW file's largest embedded JPEG instead of developing the sensor data (D1031). Only a DNG without a usable
/// JPEG is rendered, by SkiaSharp.
/// </summary>
public sealed class RawImageDecoder : IImageFormatDecoder
{
    /// <summary>
    /// The shortest longest edge a preview may have: the size of a large thumbnail. Smaller ones are index pictures.
    /// </summary>
    public const int MinPreviewEdge = 512;

    /// <summary>
    /// The most pixels an embedded JPEG may have.
    /// </summary>
    public const long MaxPreviewPixels = 200_000_000;

    /// <summary>
    /// The most pixels a DNG may have to be rendered, which takes about 10 bytes per pixel.
    /// </summary>
    public const long MaxRenderedPixels = 100_000_000;

    // 100 megapixels of 16 bits in 3 channels.
    private const long MaxRenderedBytes = 600_000_000;

    /// <inheritdoc/>
    public CapabilityDefinition Capability => KnownCapabilities.RawImages;

    /// <inheritdoc/>
    public CapabilityReason? UnavailableReason => null;

    /// <inheritdoc/>
    public bool Matches(ReadOnlySpan<byte> header) => RawFile.IsCandidate(header);

    /// <inheritdoc/>
    public bool MatchesContent(Stream content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return RawFile.TryRead(content) is not null;
    }

    /// <inheritdoc/>
    public byte[] Decode(Stream content, bool upright, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var raw = RawFile.TryRead(content) ?? throw new InvalidDataException("The file isn't a RAW picture.");
        var orientation = upright ? raw.Orientation : ImageOrientation.Normal;
        if (raw.Preview is { } preview && Math.Max(preview.Width, preview.Height) >= MinPreviewEdge)
        {
            ThrowIfTooLarge((long)preview.Width * preview.Height, MaxPreviewPixels);
            var jpeg = new byte[preview.Length];
            content.Position = preview.Offset;
            content.ReadExactly(jpeg);
            return JpegSegments.SetOrientation(jpeg, orientation);
        }

        if (!raw.IsDng)
        {
            throw new InvalidDataException("The RAW file has no embedded picture that is large enough.");
        }

        ThrowIfTooLarge(raw.LargestPixels, MaxRenderedPixels);
        return LargePictures.Convert(raw.LargestPixels, () => Render(content, orientation), cancellationToken);
    }

    /// <summary>
    /// Renders a DNG's sensor data. SkiaSharp doesn't apply the orientation, nor report it.
    /// </summary>
    private static byte[] Render(Stream content, ImageOrientation orientation)
    {
        if (content.Length > MaxRenderedBytes)
        {
            throw new InvalidDataException("The DNG is too large to be rendered.");
        }

        // A copy in memory, since a damaged DNG makes the codec seek to impossible positions. A .NET stream would throw
        // from inside native code then.
        content.Position = 0;
        var bytes = new byte[content.Length];
        content.ReadExactly(bytes);
        using var data = SkiaDecoding.Wrap(bytes);
        var codec = SKCodec.Create(data);
        try
        {
            // It gives an embedded JPEG when there is one, and that was too small.
            if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Dng)
            {
                throw new InvalidDataException("The DNG can't be rendered and has no embedded picture that is large enough.");
            }

            ThrowIfTooLarge((long)codec.Info.Width * codec.Info.Height, MaxRenderedPixels);
            using var colors = SKColorSpace.CreateSrgb();
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Opaque, colors);
            using var bitmap = new SKBitmap(info);
            if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
            {
                throw new InvalidDataException("The DNG can't be rendered.");
            }

            // The codec holds the sensor data, which would otherwise stay in memory next to the copy.
            codec.Dispose();
            var file = new BmpImage(info.Width, info.Height, hasAlpha: false);
            file.WritePicture(bitmap.GetPixelSpan());
            return file.ToFile(orientation);
        }
        finally
        {
            codec?.Dispose();
        }
    }

    private static void ThrowIfTooLarge(long pixels, long limit)
    {
        if (pixels > limit)
        {
            throw new InvalidDataException($"The RAW picture is too large: {pixels} pixels.");
        }
    }
}
