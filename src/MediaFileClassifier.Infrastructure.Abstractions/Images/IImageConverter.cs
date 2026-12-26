namespace MediaFileClassifier.Infrastructure.Abstractions.Images;

/// <summary>
/// The one place that knows the picture formats SkiaSharp can't read, such as TIFF. Every component that decodes a
/// picture file passes it through here first: a format SkiaSharp reads comes back untouched, any other one as an
/// in-memory picture SkiaSharp reads.
/// </summary>
public interface IImageConverter
{
    /// <summary>
    /// Converts a picture if SkiaSharp can't read its format.
    /// </summary>
    /// <param name="content">The picture file. It must be seekable and positioned at the start.</param>
    /// <param name="upright">
    /// <see langword="true"/> to apply the file's orientation, for callers that only see the result;
    /// <see langword="false"/> to keep the pixels as stored, for callers that apply the item's orientation themselves.
    /// </param>
    /// <param name="maxLongestEdge">
    /// Scales a converted picture down to this longest edge, for callers that keep it in memory;
    /// <see langword="null"/> for the full size.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The converted picture, or <see langword="null"/> when no conversion is needed; <paramref name="content"/> is
    /// then back at the start.
    /// </returns>
    /// <exception cref="InvalidDataException">The picture is damaged, too large, or uses an unsupported variant.</exception>
    /// <exception cref="ImageDecoderUnavailableException">This device can't decode the format.</exception>
    byte[]? TryConvert(Stream content, bool upright, int? maxLongestEdge, CancellationToken cancellationToken);
}
