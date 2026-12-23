using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

/// <summary>
/// The matching of a whole package (E07-S09-T02): every item's match in package ID order, the counts of the report,
/// and the folder map. Held in memory (user's choice, 2026-12-21): about 10–20 MB for 100k items.
/// </summary>
public sealed class PackageMatchResult
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PackageMatchResult"/> class.
    /// </summary>
    /// <param name="items">Every package item's match, in package ID order.</param>
    /// <param name="folders">The folder map.</param>
    public PackageMatchResult(IReadOnlyList<PackageItemMatch> items, PackageFolderMap folders)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(folders);
        Items = items;
        Folders = folders;
        foreach (var match in items)
        {
            switch (match.Outcome)
            {
                case PackageMatchOutcome.Matched:
                    MatchedCount++;
                    break;
                case PackageMatchOutcome.NeedsReview:
                    NeedsReviewCount++;
                    break;
                case PackageMatchOutcome.Unmatched:
                    UnmatchedCount++;
                    break;
                default:
                    UnknownTypeCount++;
                    break;
            }
        }

        CountsByKind = items
            .Where(match => match.Outcome is PackageMatchOutcome.Matched or PackageMatchOutcome.NeedsReview)
            .GroupBy(match => match.Kind)
            .ToDictionary(group => group.Key, group => group.Count());
    }

    /// <summary>
    /// Gets every package item's match, in package ID order.
    /// </summary>
    public IReadOnlyList<PackageItemMatch> Items { get; }

    /// <summary>
    /// Gets the folder map.
    /// </summary>
    public PackageFolderMap Folders { get; }

    /// <summary>
    /// Gets how many items merge automatically.
    /// </summary>
    public int MatchedCount { get; }

    /// <summary>
    /// Gets how many items need the user's review.
    /// </summary>
    public int NeedsReviewCount { get; }

    /// <summary>
    /// Gets how many items have no file in the library.
    /// </summary>
    public int UnmatchedCount { get; }

    /// <summary>
    /// Gets how many items have a media type this app doesn't know (D075).
    /// </summary>
    public int UnknownTypeCount { get; }

    /// <summary>
    /// Gets the matched and review items by how they matched, for the Matched tab's summary rows.
    /// </summary>
    public IReadOnlyDictionary<PackageMatchKind, int> CountsByKind { get; }
}
