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
    /// A bulk action in the review queue, or the undo of an operation from the edit history. The items done so far keep
    /// their changes.
    /// </summary>
    BulkAction,

    /// <summary>
    /// The merge of matches confirmed in the metadata import's report. The matches merged so far stay merged (MFC-1202).
    /// </summary>
    ImportMerge,

    /// <summary>
    /// A library backup.
    /// </summary>
    Backup,

    /// <summary>
    /// The undo of a bulk edit, review action or duplicate resolution. A switch waits for it and doesn't ask: it can't
    /// be stopped half way, so nothing is lost (MFC-1213).
    /// </summary>
    Undo,

    /// <summary>
    /// The app's own clean-up. It stops with the library and starts again at the next open, so nothing is lost and nobody
    /// is asked.
    /// </summary>
    CleanUp,
}
