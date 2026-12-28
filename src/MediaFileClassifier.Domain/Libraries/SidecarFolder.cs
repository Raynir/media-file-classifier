using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Domain.Libraries;

/// <summary>
/// The sidecar choice of an indexed folder, and how far its sidecars follow the library (E07-S10-T03).
/// </summary>
/// <param name="FolderId">The folder.</param>
/// <param name="Mode">The user's choice.</param>
public sealed record SidecarFolder(Id<IndexedFolder> FolderId, SidecarMode Mode = SidecarMode.SameAsLibrary)
{
    /// <summary>
    /// Gets the ID of the last change in the edit history that the sidecars have, or null while no sidecars are
    /// written for the folder.
    /// </summary>
    public long? Position { get; init; }

    /// <summary>
    /// Gets a value indicating whether every item of the folder still has to be written, as after turning sidecars on.
    /// </summary>
    public bool WritesAll { get; init; }

    /// <summary>
    /// Gets a value indicating whether files were skipped, e.g. because the folder is read-only. The folder's items are
    /// checked once more when the library is opened again (DNEW-569).
    /// </summary>
    public bool HasSkipped { get; init; }
}
