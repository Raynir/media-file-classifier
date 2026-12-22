namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

/// <summary>
/// How a package item was matched to the library (E07-S09-T02), in the order the ways are tried: the item's ID first
/// (D076), then the tiers of the file matching service (D121). The import report stores the numbers: don't renumber them.
/// </summary>
public enum PackageMatchKind
{
    /// <summary>
    /// Nothing matched, or the item's media type is unknown.
    /// </summary>
    None,

    /// <summary>
    /// The library has an item with the package item's ID: the same item, e.g. a package from this library.
    /// </summary>
    SameId,

    /// <summary>
    /// The same full content hash.
    /// </summary>
    ContentHash,

    /// <summary>
    /// The same fingerprint and size.
    /// </summary>
    Fingerprint,

    /// <summary>
    /// A look-alike picture (perceptual hash). Needs the user's confirmation.
    /// </summary>
    LookAlike,

    /// <summary>
    /// The same file name and size or modification time. Needs the user's confirmation.
    /// </summary>
    NameAndMetadata,
}

/// <summary>
/// What the import does with a package item. The import report stores the numbers: don't renumber them.
/// </summary>
public enum PackageMatchOutcome
{
    /// <summary>
    /// Matched by ID, content hash or fingerprint: merged automatically into each candidate (D076).
    /// </summary>
    Matched,

    /// <summary>
    /// A look-alike or name match: merged only when the user confirms it in the report (D076, D930).
    /// </summary>
    NeedsReview,

    /// <summary>
    /// No file in the library: not imported, and listed in the report.
    /// </summary>
    Unmatched,

    /// <summary>
    /// A media type this app doesn't know (a newer minor format): skipped and counted (D075).
    /// </summary>
    UnknownType,
}

/// <summary>
/// Why a package item is unmatched (design E07-S09 section 5.3). "You skipped it" is the user's decision in the
/// report, not a matching result. The import report stores the numbers: don't renumber them.
/// </summary>
public enum PackageUnmatchedReason
{
    /// <summary>
    /// No file matched.
    /// </summary>
    NotFound,

    /// <summary>
    /// No file matched, and the item's package folder maps to no folder of the library.
    /// </summary>
    FolderNotInLibrary,
}
