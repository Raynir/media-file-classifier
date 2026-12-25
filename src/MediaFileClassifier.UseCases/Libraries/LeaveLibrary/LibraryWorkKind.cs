namespace MediaFileClassifier.UseCases.Libraries.LeaveLibrary;

/// <summary>
/// Work that is cancelled when its library closes and doesn't continue later (D1009), in the order it's listed.
/// </summary>
public enum LibraryWorkKind
{
    /// <summary>
    /// A metadata export.
    /// </summary>
    MetadataExport,

    /// <summary>
    /// A bulk action in the review queue. The items done so far keep their changes.
    /// </summary>
    BulkAction,

    /// <summary>
    /// A library backup.
    /// </summary>
    Backup,

    /// <summary>
    /// The undo of a bulk edit or of a review action. A switch waits for it and doesn't ask: it can't be stopped half
    /// way, so nothing is lost (MFC-1213).
    /// </summary>
    Undo,
}
