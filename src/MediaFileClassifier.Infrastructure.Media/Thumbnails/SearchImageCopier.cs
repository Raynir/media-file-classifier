using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Media.Thumbnails;

/// <summary>
/// Makes the small WebP copy of a saved search's reference picture (E09-S09-T01) with the thumbnail code, as the custom
/// collection covers do (D705).
/// </summary>
public sealed class SearchImageCopier : ISearchImageCopier
{
    /// <inheritdoc />
    public Task<byte[]?> CopyAsync(ReadOnlyMemory<byte> picture, CancellationToken cancellationToken)
    {
        // Decoding is CPU work, so it runs on the thread pool, not the caller's.
        var bytes = picture.ToArray();
        return Task.Run(() => Copy(bytes, cancellationToken), cancellationToken);
    }

    private static byte[]? Copy(byte[] picture, CancellationToken cancellationToken)
    {
        try
        {
            using var data = SKData.CreateCopy(picture);
            using var codec = SKCodec.Create(data);
            if (codec is null)
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            using var decoded = SkiaDecoding.DecodeStill(codec, ISearchImageCopier.LongestEdge * 2, ISearchImageCopier.LongestEdge);
            using var upright = OrientationTransform.Apply(decoded, (ImageOrientation)(int)codec.EncodedOrigin);
            using var scaled = ThumbnailEncoder.ScaleDown(upright, ISearchImageCopier.LongestEdge);
            using var encoded = (scaled ?? upright).Encode(SKEncodedImageFormat.Webp, ThumbnailEncoder.Quality);
            return encoded?.ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or NotSupportedException or OutOfMemoryException)
        {
            return null;
        }
    }
}
