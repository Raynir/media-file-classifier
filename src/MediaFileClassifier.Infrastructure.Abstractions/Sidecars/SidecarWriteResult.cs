namespace MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

/// <summary>
/// Outcome of a sidecar write. In every case but <see cref="Written"/> the files are as they were.
/// </summary>
public enum SidecarWriteResult
{
    /// <summary>
    /// The sidecar was created or updated.
    /// </summary>
    Written,

    /// <summary>
    /// The sidecar already has these values, or there is nothing to put in a new one.
    /// </summary>
    Unchanged,

    /// <summary>
    /// The media file isn't there, so a sidecar would be an orphan. A disconnected drive gives this too, so it doesn't
    /// prove that the file was deleted.
    /// </summary>
    MediaMissing,

    /// <summary>
    /// The existing sidecar isn't valid XMP, or nests too deeply to read safely. It needs the user: writing would lose what another tool stored.
    /// </summary>
    Damaged,

    /// <summary>
    /// The folder or the sidecar is read-only for this user.
    /// </summary>
    AccessDenied,

    /// <summary>
    /// Another program has the sidecar open or changed it during the write. Trying again later can work.
    /// </summary>
    InUse,

    /// <summary>
    /// The disk is full. The next sidecar would fail as well.
    /// </summary>
    DiskFull,
}
