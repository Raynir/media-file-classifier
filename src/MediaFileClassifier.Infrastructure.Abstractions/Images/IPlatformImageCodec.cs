using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;

namespace MediaFileClassifier.Infrastructure.Abstractions.Images;

/// <summary>
/// The operating system's picture decoder (D1030). Each platform's head registers its own; where there is none, the
/// formats are reported as unavailable.
/// </summary>
public interface IPlatformImageCodec
{
    /// <summary>
    /// Gets why a format can't be decoded on this device. The first call may take a moment to find out.
    /// </summary>
    /// <param name="format">The format.</param>
    /// <returns>The reason, or <see langword="null"/> when the format can be decoded.</returns>
    CapabilityReason? GetUnavailableReason(PlatformImageFormat format);

    /// <summary>
    /// Opens a file's main picture without decoding its pixels.
    /// </summary>
    /// <param name="content">The seekable file, positioned at the start. It must stay open while the picture is in use.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The picture.</returns>
    /// <exception cref="InvalidDataException">The file is damaged or uses an unsupported variant.</exception>
    IPlatformImage Open(Stream content, CancellationToken cancellationToken);
}
