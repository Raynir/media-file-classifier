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
    /// Gets the position in the edit history at which the folder got sidecars for the first time. It stays when they are
    /// turned off: a tag removed since then may still be in a sidecar (DNEW-573).
    /// </summary>
    public long? Since { get; init; }

    /// <summary>
    /// Gets a value indicating whether every item of the folder still has to be written, as after turning sidecars on.
    /// </summary>
    public bool WritesAll { get; init; }

    /// <summary>
    /// Gets a value indicating whether files were skipped, e.g. because the folder is read-only. The folder's items are
    /// checked once more when the library is opened again (DNEW-569).
    /// </summary>
    public bool HasSkipped { get; init; }

    /// <summary>
    /// Forgets the progress, so all items are written the next time the folder gets sidecars.
    /// </summary>
    /// <returns>The choice, and since when there can be sidecars.</returns>
    public SidecarFolder Reset() => new(FolderId, Mode) { Since = Since };

    /// <summary>
    /// Takes over the items of a folder inside this one. All items are written again, as those of the other folder can be
    /// behind. Its Off stays in force unless the user chose something for this folder (DNEW-574).
    /// </summary>
    /// <param name="inner">The folder merged into this one.</param>
    /// <returns>The merged entry.</returns>
    public SidecarFolder Merge(SidecarFolder inner)
    {
        ArgumentNullException.ThrowIfNull(inner);

        var mode = Mode == SidecarMode.SameAsLibrary && inner.Mode == SidecarMode.Off ? SidecarMode.Off : Mode;
        return new SidecarFolder(FolderId, mode) { Since = Since < inner.Since ? Since : inner.Since ?? Since };
    }
}
