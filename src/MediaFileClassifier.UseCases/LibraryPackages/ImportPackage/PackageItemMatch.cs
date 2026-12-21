using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

/// <summary>
/// How a package item was matched to the library (E07-S09-T02), in the order the ways are tried: the item's ID first
/// (D076), then the tiers of the file matching service (D121).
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
/// What the import does with a package item.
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
/// report, not a matching result.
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

/// <summary>
/// A library item a package item matched.
/// </summary>
/// <param name="ItemId">The library item.</param>
/// <param name="FolderId">Its folder.</param>
/// <param name="Path">Its path in the folder.</param>
/// <param name="Similarity">For a look-alike, how similar the pictures are, 0–100: the share of the 64 perceptual hash
/// bits that are the same, rounded down. 87 to 100 for a match.</param>
public sealed record PackageMatchCandidate(Id<MediaItem> ItemId, Id<IndexedFolder> FolderId, RelativePath Path, int? Similarity = null);

/// <summary>
/// The matching of one package item: the facts of the package side and the library items it matched, best first.
/// </summary>
/// <param name="Item">The package item's match keys.</param>
/// <param name="Kind">How it matched.</param>
/// <param name="Candidates">The matched library items, best first. An automatic match applies to each (D076); a
/// review row shows the first and "Also matches {n} other files".</param>
/// <param name="Reason">Why an unmatched item has no match.</param>
public sealed record PackageItemMatch(
    PackageItem Item,
    PackageMatchKind Kind,
    IReadOnlyList<PackageMatchCandidate> Candidates,
    PackageUnmatchedReason? Reason = null)
{
    /// <summary>
    /// Gets what the import does with the item.
    /// </summary>
    public PackageMatchOutcome Outcome => Item.MediaType is null
        ? PackageMatchOutcome.UnknownType
        : Kind switch
        {
            PackageMatchKind.SameId or PackageMatchKind.ContentHash or PackageMatchKind.Fingerprint => PackageMatchOutcome.Matched,
            PackageMatchKind.LookAlike or PackageMatchKind.NameAndMetadata => PackageMatchOutcome.NeedsReview,
            _ => PackageMatchOutcome.Unmatched,
        };

    /// <summary>
    /// Gets the similarity of the best look-alike candidate, or <see langword="null"/>.
    /// </summary>
    public int? Similarity => Candidates.Count > 0 ? Candidates[0].Similarity : null;
}
