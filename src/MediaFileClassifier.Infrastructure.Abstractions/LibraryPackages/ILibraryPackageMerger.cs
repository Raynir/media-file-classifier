using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

/// <summary>
/// Merges the metadata of matched package items into the open library (E07-S09-T03), by the final merge rules in
/// <c>docs/library-package-format.md</c>. The whole merge is one write transaction (user's choice, 2026-12-21): a
/// cancel or a failure rolls it back, so the library stays as it was.
/// </summary>
public interface ILibraryPackageMerger
{
    /// <summary>
    /// Merges each pair's package item into its library item, in the order given.
    /// </summary>
    /// <param name="packagePath">The package to read (an opened package's <c>ReadPath</c>); it isn't changed.</param>
    /// <param name="pairs">The package item and the library item it merges into. A package item matched to several
    /// library items comes once per library item; several package items for one library item merge one after the
    /// other.</param>
    /// <param name="progress">Gets the number of pairs merged so far, now and then.</param>
    /// <param name="cancellationToken">Cancels the merge, which rolls it back.</param>
    /// <returns>What changed, and the conflicts for the report.</returns>
    Task<PackageMergeResult> MergeAsync(
        string packagePath,
        IReadOnlyList<PackageMergePair> pairs,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// A package item and the library item its metadata merges into.
/// </summary>
/// <param name="PackageItemId">The item's ID in the package.</param>
/// <param name="TargetItemId">The library item.</param>
public sealed record PackageMergePair(Guid PackageItemId, Id<MediaItem> TargetItemId);

/// <summary>
/// What a merge did.
/// </summary>
/// <param name="MergedCount">Pairs merged.</param>
/// <param name="ChangedItemIds">Library items whose data the merge changed.</param>
/// <param name="ReturnedToReview">Library items the merge sent back to Unreviewed, because their effective values
/// changed (D021).</param>
/// <param name="Conflicts">Values where both sides differ and neither is newer; the library's value stays.</param>
/// <param name="SkippedRows">Rows with a value this app doesn't know (a newer minor format, D075).</param>
public sealed record PackageMergeResult(
    int MergedCount,
    IReadOnlyList<Id<MediaItem>> ChangedItemIds,
    IReadOnlyList<Id<MediaItem>> ReturnedToReview,
    IReadOnlyList<PackageMergeConflict> Conflicts,
    int SkippedRows);

/// <summary>
/// A value in conflict (D935): the library's value stays effective until the user takes the incoming one.
/// </summary>
/// <param name="TargetItemId">The library item.</param>
/// <param name="PackageItemId">The package item the incoming value comes from.</param>
/// <param name="Kind">What is in conflict.</param>
/// <param name="Field">The field, for <see cref="PackageConflictKind.UserValue"/>.</param>
/// <param name="Tag">The tag, for <see cref="PackageConflictKind.Tag"/>.</param>
/// <param name="Incoming">The incoming user value, for <see cref="PackageConflictKind.UserValue"/>.</param>
/// <param name="IncomingFlag">For a favorite: the incoming mark. For a tag: <see langword="true"/> when the incoming
/// side has the tag, <see langword="false"/> when it removed it. For a review status: whether it's Reviewed.</param>
/// <param name="IncomingOutcome">The incoming review outcome, for <see cref="PackageConflictKind.ReviewStatus"/>.</param>
/// <param name="IncomingChangedAt">When the incoming side changed it, when known.</param>
public sealed record PackageMergeConflict(
    Id<MediaItem> TargetItemId,
    Guid PackageItemId,
    PackageConflictKind Kind,
    DescriptiveField? Field = null,
    TagName? Tag = null,
    FieldValue? Incoming = null,
    bool? IncomingFlag = null,
    ReviewOutcome? IncomingOutcome = null,
    DateTimeOffset? IncomingChangedAt = null);

/// <summary>
/// What a <see cref="PackageMergeConflict"/> is about.
/// </summary>
public enum PackageConflictKind
{
    /// <summary>
    /// A user field value that differs on both sides.
    /// </summary>
    UserValue,

    /// <summary>
    /// A tag on one side and its tombstone on the other, changed at the same time.
    /// </summary>
    Tag,

    /// <summary>
    /// A favorite mark that differs, with equal or no change times.
    /// </summary>
    Favorite,

    /// <summary>
    /// A review status or outcome that differs, with equal or no change times.
    /// </summary>
    ReviewStatus,
}
