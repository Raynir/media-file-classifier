namespace MediaFileClassifier.Domain.Libraries;

/// <summary>
/// Whether the media files of an indexed folder get XMP sidecars (E07-S10-T03). The names are stored, so keep them stable.
/// </summary>
public enum SidecarMode
{
    /// <summary>
    /// As <see cref="LibrarySettings.SidecarsEnabled"/> says.
    /// </summary>
    SameAsLibrary,

    /// <summary>
    /// Sidecars are written.
    /// </summary>
    On,

    /// <summary>
    /// No sidecars are written.
    /// </summary>
    Off,
}
