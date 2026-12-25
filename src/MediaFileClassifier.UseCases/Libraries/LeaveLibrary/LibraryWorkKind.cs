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
    /// The app's own clean-up. It stops with the library and starts again at the next open, so nothing is lost and nobody
    /// is asked.
    /// </summary>
    CleanUp,
}
