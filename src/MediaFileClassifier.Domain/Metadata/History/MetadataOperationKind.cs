namespace MediaFileClassifier.Domain.Metadata.History;

/// <summary>
/// What wrote a change of metadata (E07-S07). The numbers are stored in the library, so they never change.
/// </summary>
public enum MetadataOperationKind
{
    /// <summary>The user saved one item in the editor.</summary>
    Edit = 0,

    /// <summary>The user edited several items at once.</summary>
    BulkEdit = 1,

    /// <summary>The user accepted, rejected or edited an item in Review.</summary>
    Review = 2,

    /// <summary>An analyzer's run became the item's AI layer.</summary>
    Analysis = 3,

    /// <summary>The AI results of an item were removed.</summary>
    AiResultsRemoved = 4,

    /// <summary>Metadata came from another library's package, or from the XMP sidecar of a new file.</summary>
    Import = 5,

    /// <summary>The metadata of a duplicate was merged into the file that is kept.</summary>
    DuplicateMerge = 6,

    /// <summary>A RAW file and its picture became a pair or were separated, and share or take over their metadata.</summary>
    Pairing = 7,

    /// <summary>Values or tags were read from the file again.</summary>
    FileRead = 8,

    /// <summary>A tag was renamed on every item.</summary>
    TagRename = 9,

    /// <summary>A tag was merged into another one on every item.</summary>
    TagMerge = 10,

    /// <summary>A tag was deleted from every item.</summary>
    TagDelete = 11,

    /// <summary>A custom field's type changed, with its values.</summary>
    CustomFieldChange = 12,

    /// <summary>A custom field was deleted with its values.</summary>
    CustomFieldDelete = 13,

    /// <summary>A used choice of a custom field was deleted.</summary>
    CustomFieldChoiceDelete = 14,

    /// <summary>The user put earlier values of an item back from its history.</summary>
    Restore = 15,

    /// <summary>An earlier operation was undone.</summary>
    Undo = 16,
}
