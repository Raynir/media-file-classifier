using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Picks the registered <see cref="IImageFormatDecoder"/> by the picture's leading bytes.
/// </summary>
/// <param name="decoders">The decoders.</param>
public sealed class ImageConverter(IEnumerable<IImageFormatDecoder> decoders) : IImageConverter
{
    private readonly IImageFormatDecoder[] decoders = [.. decoders];

    /// <inheritdoc/>
    public byte[]? TryConvert(Stream content, bool upright, int? maxLongestEdge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        Span<byte> buffer = stackalloc byte[IImageFormatDecoder.HeaderLength];
        var header = buffer[..content.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)];
        content.Position = 0;
        foreach (var decoder in decoders)
        {
            if (!decoder.Matches(header))
            {
                continue;
            }

            var matches = decoder.MatchesContent(content);
            content.Position = 0;
            if (!matches)
            {
                continue;
            }

            if (decoder.UnavailableReason is not null)
            {
                throw new ImageDecoderUnavailableException(decoder.Capability);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var file = decoder.Decode(content, upright, cancellationToken);
            return maxLongestEdge is { } edge ? ScaleDown(file, edge) : file;
        }

        return null;
    }

    private static byte[] ScaleDown(byte[] file, int longestEdge)
    {
        using var data = SkiaDecoding.Wrap(file);
        using var codec = SkiaDecoding.OpenCodec(data);
        if (Math.Max(codec.Info.Width, codec.Info.Height) <= longestEdge)
        {
            return file;
        }

        using var decoded = SkiaDecoding.DecodeStill(codec, longestEdge * 2, longestEdge);
        using var upright = OrientationTransform.Apply(decoded, (ImageOrientation)(int)codec.EncodedOrigin);
        using var scaled = ThumbnailEncoder.ScaleDown(upright, longestEdge);
        using var encoded = (scaled ?? upright).Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidDataException("The picture can't be scaled.");
        return encoded.ToArray();
    }
}
