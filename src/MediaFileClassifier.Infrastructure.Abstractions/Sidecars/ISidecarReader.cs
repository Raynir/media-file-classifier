namespace MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

/// <summary>
/// Reads the XMP sidecar of a media file (E07-S10-T05).
/// </summary>
public interface ISidecarReader
{
    /// <summary>
    /// Reads the title, description and keywords of the media file's sidecar, in either naming form (D042).
    /// </summary>
    /// <param name="mediaPath">Full path of the media file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What the sidecar has, or why it couldn't be read.</returns>
    /// <exception cref="IOException">Another file-system failure, such as a drive disconnected during the read.</exception>
    Task<SidecarReadResult> ReadAsync(string mediaPath, CancellationToken cancellationToken);
}
