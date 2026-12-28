using MediaFileClassifier.Domain.Libraries;

namespace MediaFileClassifier.UseCases.Sidecars;

/// <summary>
/// What one run did to the sidecars of a folder (E07-S10-T03).
/// </summary>
/// <param name="Folder">The folder.</param>
public sealed record SidecarTally(IndexedFolder Folder)
{
    /// <summary>
    /// Gets the number of sidecars created or updated.
    /// </summary>
    public int Written { get; init; }

    /// <summary>
    /// Gets the number of files skipped because their folder or sidecar is read-only.
    /// </summary>
    public int ReadOnly { get; init; }

    /// <summary>
    /// Gets the number of files skipped because their sidecar is damaged (D1204).
    /// </summary>
    public int Damaged { get; init; }

    /// <summary>
    /// Gets the number of files whose sidecar couldn't be written for another reason, e.g. it stayed open in another program.
    /// </summary>
    public int Failed { get; init; }

    /// <summary>
    /// Gets the number of files that weren't there although the library doesn't know that yet. The user isn't told: a
    /// rescan finds out.
    /// </summary>
    public int Gone { get; init; }

    /// <summary>
    /// Gets a value indicating whether files were skipped that have to be looked at again (DNEW-569).
    /// </summary>
    public bool HasSkipped => ReadOnly + Failed + Gone > 0;

    /// <summary>
    /// Gets a value indicating whether the run stopped because the disk is full. The changes wait for the next run.
    /// </summary>
    public bool IsDiskFull { get; init; }

    /// <summary>
    /// Gets a value indicating whether a sidecar couldn't be written.
    /// </summary>
    public bool HasProblems => IsDiskFull || ReadOnly + Damaged + Failed > 0;
}
