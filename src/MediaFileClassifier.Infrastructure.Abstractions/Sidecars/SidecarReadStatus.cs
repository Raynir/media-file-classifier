namespace MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

/// <summary>
/// Outcome of reading a sidecar.
/// </summary>
public enum SidecarReadStatus
{
    /// <summary>
    /// The sidecar was read. It may still have none of the values the app knows.
    /// </summary>
    Read,

    /// <summary>
    /// The media file has no sidecar.
    /// </summary>
    NotFound,

    /// <summary>
    /// The file isn't valid XMP.
    /// </summary>
    Damaged,

    /// <summary>
    /// Another program is writing the sidecar, so a later try may work.
    /// </summary>
    InUse,

    /// <summary>
    /// The user has no right to read the sidecar.
    /// </summary>
    AccessDenied,
}
