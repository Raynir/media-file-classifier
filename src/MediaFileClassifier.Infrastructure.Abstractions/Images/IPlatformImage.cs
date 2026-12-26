namespace MediaFileClassifier.Infrastructure.Abstractions.Images;

/// <summary>
/// A picture opened by <see cref="IPlatformImageCodec"/>.
/// </summary>
public interface IPlatformImage : IDisposable
{
    /// <summary>
    /// Gets the width in pixels, after the rotation and cropping the file asks for.
    /// </summary>
    int Width { get; }

    /// <summary>
    /// Gets the height in pixels, after the rotation and cropping the file asks for.
    /// </summary>
    int Height { get; }

    /// <summary>
    /// Decodes the picture, upright and converted to sRGB.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Opaque BGRA pixels of 8 bits per channel, top row first, without padding between the rows.</returns>
    /// <exception cref="InvalidDataException">The picture is damaged or uses an unsupported variant.</exception>
    byte[] ReadPixels(CancellationToken cancellationToken);
}
