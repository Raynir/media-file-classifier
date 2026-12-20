using MediaFileClassifier.Infrastructure.Abstractions.Search;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Media.Thumbnails;

/// <summary>
/// Makes the small WebP copy of an image search's reference picture, for saved searches (E09-S09-T01) and the search
/// history (E09-S08), with the thumbnail code, as the custom collection covers do (D705).
/// </summary>
public sealed class SearchImageCopier : ISearchImageCopier
{
    // The search accepts at most 64 MiB of file (LoadReferenceImageQuery.MaxBytes); the pixels get the covers' limit.
    private const long MaxPixels = 64 * 1_000_000L;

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
            if (codec is null || (long)codec.Info.Width * codec.Info.Height > MaxPixels)
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();

            // A still WebP that is small and upright already is a copy: encoding it again would only lose quality.
            if (codec is { EncodedFormat: SKEncodedImageFormat.Webp, FrameCount: <= 1, EncodedOrigin: SKEncodedOrigin.TopLeft }
                && Math.Max(codec.Info.Width, codec.Info.Height) <= ISearchImageCopier.LongestEdge)
            {
                return picture;
            }

            return SmallImageCopy.Encode(codec, ISearchImageCopier.LongestEdge);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or NotSupportedException or OutOfMemoryException)
        {
            return null;
        }
    }
}
