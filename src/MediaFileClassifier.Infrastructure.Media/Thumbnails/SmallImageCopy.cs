using MediaFileClassifier.Domain.Metadata;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Media.Thumbnails;

/// <summary>
/// Makes the small upright WebP copies of pictures from outside the library: collection covers (E11-S03-T03) and the
/// pictures of image searches (E09-S08). Decoding and scaling reuse the thumbnail code.
/// </summary>
internal static class SmallImageCopy
{
    /// <summary>
    /// Decodes a picture's still (an animation's first frame), turns it upright and scales it down to the longest edge.
    /// </summary>
    /// <param name="codec">The picture.</param>
    /// <param name="longestEdge">The longest edge of the copy, in pixels.</param>
    /// <returns>The WebP bytes, or <see langword="null"/> when the copy can't be encoded.</returns>
    /// <exception cref="InvalidDataException">The picture can't be decoded.</exception>
    public static byte[]? Encode(SKCodec codec, int longestEdge)
    {
        using var decoded = SkiaDecoding.DecodeStill(codec, longestEdge * 2, longestEdge);
        using var upright = OrientationTransform.Apply(decoded, (ImageOrientation)(int)codec.EncodedOrigin);
        using var scaled = ThumbnailEncoder.ScaleDown(upright, longestEdge);
        using var encoded = (scaled ?? upright).Encode(SKEncodedImageFormat.Webp, ThumbnailEncoder.Quality);
        return encoded?.ToArray();
    }
}
