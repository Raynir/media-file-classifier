using System.Runtime.InteropServices;

namespace MediaFileClassifier.Infrastructure.Abstractions.Images;

/// <summary>
/// Conversion of picture files held in memory.
/// </summary>
public static class ImageConverterExtensions
{
    /// <summary>
    /// Converts a picture if SkiaSharp can't read its format, and turns it upright then.
    /// </summary>
    /// <param name="converter">The converter.</param>
    /// <param name="image">The picture file.</param>
    /// <param name="maxLongestEdge">The longest edge of a converted picture, or <see langword="null"/> for the full size.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The converted picture, or <paramref name="image"/> itself when no conversion is needed.</returns>
    /// <exception cref="InvalidDataException">The picture can't be decoded.</exception>
    public static ReadOnlyMemory<byte> ConvertIfNeeded(this IImageConverter converter, ReadOnlyMemory<byte> image, int? maxLongestEdge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(converter);
        using var stream = MemoryMarshal.TryGetArray(image, out var segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(image.ToArray(), writable: false);
        return converter.TryConvert(stream, upright: true, maxLongestEdge, cancellationToken) is { } converted ? converted : image;
    }
}
