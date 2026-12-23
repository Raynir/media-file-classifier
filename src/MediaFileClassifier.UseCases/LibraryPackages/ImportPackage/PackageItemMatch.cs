using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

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
