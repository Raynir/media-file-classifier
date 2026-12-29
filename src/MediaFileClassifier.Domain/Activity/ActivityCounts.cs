namespace MediaFileClassifier.Domain.Activity;

/// <summary>
/// The names of the counts an <see cref="ActivityEvent"/> can carry. The event stores plain numbers under these
/// names, and the view turns them into text in the user's language, so what is stored doesn't depend on the language.
/// </summary>
public static class ActivityCounts
{
    /// <summary>Items the activity handled in all.</summary>
    public const string Items = "items";

    /// <summary>Items added to the library.</summary>
    public const string Added = "added";

    /// <summary>Items that failed.</summary>
    public const string Failed = "failed";

    /// <summary>Items whose file changed.</summary>
    public const string Modified = "modified";

    /// <summary>Items whose file moved.</summary>
    public const string Moved = "moved";

    /// <summary>Items whose file is gone.</summary>
    public const string Missing = "missing";

    /// <summary>Folders the activity covered.</summary>
    public const string Folders = "folders";

    /// <summary>Folders that were offline.</summary>
    public const string Offline = "offline";

    /// <summary>Items the user edited or resolved.</summary>
    public const string Edited = "edited";

    /// <summary>Items whose last edit was put back.</summary>
    public const string Restored = "restored";

    /// <summary>Items whose AI results the user accepted in review.</summary>
    public const string Accepted = "accepted";

    /// <summary>Items whose AI results the user rejected in review.</summary>
    public const string Rejected = "rejected";

    /// <summary>Items queued for re-analysis from review.</summary>
    public const string Reanalyzed = "reanalyzed";

    /// <summary>
    /// Items a metadata import matched.
    /// </summary>
    public const string Matched = "matched";

    /// <summary>
    /// Which metadata import a row is about: when it finished, in Unix milliseconds, as the stored report has it.
    /// </summary>
    public const string MetadataImport = "metadataImport";

    /// <summary>
    /// Set to 1 on the row of an undone metadata import.
    /// </summary>
    public const string Undone = "undone";

    /// <summary>
    /// XMP sidecars created or updated.
    /// </summary>
    public const string SidecarsWritten = "sidecarsWritten";

    /// <summary>
    /// Files without an updated sidecar because it, or the folder, is read-only.
    /// </summary>
    public const string SidecarsReadOnly = "sidecarsReadOnly";

    /// <summary>
    /// Files whose sidecar is damaged and was left as it is.
    /// </summary>
    public const string SidecarsDamaged = "sidecarsDamaged";

    /// <summary>Which change a tag operation made: the number of its operation kind. Words the event, never shown.</summary>
    public const string TagKind = "tagKind";

    /// <summary>How many tags a tag operation changed. Words the event, never shown.</summary>
    public const string TagSources = "tagSources";
}
