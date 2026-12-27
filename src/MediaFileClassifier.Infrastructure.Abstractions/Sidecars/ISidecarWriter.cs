namespace MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

/// <summary>
/// Writes metadata to the XMP sidecar of a media file (E07-S10-T01). The media file is never modified (D008).
/// </summary>
public interface ISidecarWriter
{
    /// <summary>
    /// Merges the changes into the media file's sidecar, or creates one. The new content replaces the old in one step, so
    /// an interrupted write leaves the old sidecar whole.
    /// </summary>
    /// <param name="mediaPath">Full path of the media file.</param>
    /// <param name="update">The changes.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What happened.</returns>
    /// <exception cref="IOException">Another file-system failure, such as a full disk or a drive disconnected during the write.</exception>
    Task<SidecarWriteResult> WriteAsync(string mediaPath, SidecarUpdate update, CancellationToken cancellationToken);
}
