namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

/// <summary>
/// Stores the report of the last metadata import with the library (E07-S09, D935), so it survives a restart: the
/// matches, the reviews still to do, the conflicts and the user's choices.
/// </summary>
public interface IPackageImportReportStore
{
    /// <summary>
    /// Raised after the report changed, on any thread.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Stores the report of a finished import in place of the previous one, in one write.
    /// </summary>
    /// <param name="report">The report.</param>
    /// <param name="cancellationToken">Cancels the write, which keeps the previous report.</param>
    /// <returns>A task that completes when the report is stored.</returns>
    Task ReplaceAsync(PackageImportReport report, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the header and the counts of the stored report.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The overview, or <see langword="null"/> when the library has no report.</returns>
    Task<PackageImportOverview?> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a page of one tab's items. Items to review come most similar first, the others by folder and path.
    /// </summary>
    /// <param name="filter">Which items.</param>
    /// <param name="offset">The first item, from 0.</param>
    /// <param name="limit">The most items to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items with their matches.</returns>
    Task<IReadOnlyList<PackageImportEntry>> GetItemsAsync(
        PackageImportItemFilter filter,
        int offset,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts a tab's items.
    /// </summary>
    /// <param name="filter">Which items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of items.</returns>
    Task<int> CountItemsAsync(PackageImportItemFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets items by their package IDs, e.g. to merge the matches the user confirmed.
    /// </summary>
    /// <param name="packageItemIds">The package items. One that isn't in the report is left out.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items with their matches, in no particular order.</returns>
    Task<IReadOnlyList<PackageImportEntry>> GetItemsAsync(
        IReadOnlyCollection<Guid> packageItemIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets every conflict, decided ones included, grouped by library item.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The conflicts.</returns>
    Task<IReadOnlyList<PackageImportConflict>> GetConflictsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the user's decision for items that need review; <see cref="PackageItemDecision.None"/> puts them back in
    /// the review. Items that don't need review or are merged already are left as they are, with their part of
    /// <paramref name="merge"/>.
    /// </summary>
    /// <param name="packageItemIds">The package items.</param>
    /// <param name="decision">The decision.</param>
    /// <param name="at">When the user decided.</param>
    /// <param name="merge">What merging the items did, for <see cref="PackageItemDecision.Merge"/>: its changes and
    /// conflicts are added to the report.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the decision is stored.</returns>
    Task DecideItemsAsync(
        IReadOnlyCollection<Guid> packageItemIds,
        PackageItemDecision decision,
        DateTimeOffset at,
        PackageMergeResult? merge = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the user's choice for conflicts. It doesn't change the library items. A conflict whose incoming value was
    /// taken keeps that choice.
    /// </summary>
    /// <param name="conflictIds">The conflicts' numbers in the report.</param>
    /// <param name="decision">The choice.</param>
    /// <param name="at">When the user chose.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the choice is stored.</returns>
    Task DecideConflictsAsync(
        IReadOnlyCollection<long> conflictIds,
        PackageConflictDecision decision,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets the pre-import backup after its file was deleted, which ends Undo (D931).
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when it's stored.</returns>
    Task ForgetBackupAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts what changed in the library's items since the report's import ended: what Undo would lose.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The counts, or <see langword="null"/> without a report.</returns>
    Task<PackageImportItemChanges?> GetItemChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// A whole report to store.
/// </summary>
/// <param name="Import">The header.</param>
/// <param name="Items">Every package item, with an ID of its own.</param>
/// <param name="Matches">The items' matches, with what the merge changed.</param>
/// <param name="Conflicts">The conflicts.</param>
public sealed record PackageImportReport(
    PackageImport Import,
    IReadOnlyList<PackageImportItem> Items,
    IReadOnlyList<PackageImportMatch> Matches,
    IReadOnlyList<PackageImportConflict> Conflicts);

/// <summary>
/// A package item of the report with the library items it matched, best first.
/// </summary>
/// <param name="Item">The package item.</param>
/// <param name="Matches">Its matches.</param>
public sealed record PackageImportEntry(PackageImportItem Item, IReadOnlyList<PackageImportMatch> Matches);

/// <summary>
/// The header and the counts of the stored report.
/// </summary>
/// <param name="Import">The header.</param>
/// <param name="ItemCounts">The items by how they matched and what the user decided.</param>
/// <param name="ConflictCounts">The conflicts by the user's choice.</param>
/// <param name="ReturnedToReview">The library items that went back to Unreviewed (D021).</param>
public sealed record PackageImportOverview(
    PackageImport Import,
    IReadOnlyList<PackageImportItemCount> ItemCounts,
    IReadOnlyDictionary<PackageConflictDecision, int> ConflictCounts,
    int ReturnedToReview)
{
    /// <summary>Gets the number of package items in the report.</summary>
    public int ItemCount => ItemCounts.Sum(count => count.Count);

    /// <summary>Gets the merged items: automatic matches and the ones the user confirmed.</summary>
    public int MatchedCount => CountOf(PackageImportTab.Matched);

    /// <summary>Gets the items still to review.</summary>
    public int NeedsReviewCount => CountOf(PackageImportTab.NeedsReview);

    /// <summary>Gets the items without a match, the ones the user skipped included.</summary>
    public int UnmatchedCount => CountOf(PackageImportTab.Unmatched);

    /// <summary>Gets the items of a media type this app doesn't know (D075).</summary>
    public int UnknownTypeCount => ItemCounts.Where(count => count.Outcome == PackageMatchOutcome.UnknownType).Sum(count => count.Count);

    /// <summary>Gets the conflicts the user hasn't decided.</summary>
    public int OpenConflictCount => ConflictCounts.GetValueOrDefault(PackageConflictDecision.None);

    private int CountOf(PackageImportTab tab) => ItemCounts.Where(count => count.Tab == tab).Sum(count => count.Count);
}

/// <summary>
/// The number of report items that matched and were decided the same way.
/// </summary>
/// <param name="Outcome">What the matching found.</param>
/// <param name="Kind">How the items matched.</param>
/// <param name="Reason">Why unmatched items have no match.</param>
/// <param name="Decision">The user's decision.</param>
/// <param name="Count">The number of items.</param>
public sealed record PackageImportItemCount(
    PackageMatchOutcome Outcome,
    PackageMatchKind Kind,
    PackageUnmatchedReason? Reason,
    PackageItemDecision Decision,
    int Count)
{
    /// <summary>
    /// Gets the tab that lists the items, or <see langword="null"/> for unknown types, which are only counted.
    /// </summary>
    public PackageImportTab? Tab => (Outcome, Decision) switch
    {
        (PackageMatchOutcome.Matched, _) or (PackageMatchOutcome.NeedsReview, PackageItemDecision.Merge) => PackageImportTab.Matched,
        (PackageMatchOutcome.Unmatched, _) or (PackageMatchOutcome.NeedsReview, PackageItemDecision.Skip) => PackageImportTab.Unmatched,
        (PackageMatchOutcome.NeedsReview, _) => PackageImportTab.NeedsReview,
        _ => null,
    };
}

/// <summary>
/// The item tabs of the report (design E07-S09 section 5).
/// </summary>
public enum PackageImportTab
{
    /// <summary>Automatic matches, and reviewed ones the user merged.</summary>
    Matched,

    /// <summary>Matches the user hasn't decided.</summary>
    NeedsReview,

    /// <summary>Items without a match, and matches the user skipped.</summary>
    Unmatched,
}

/// <summary>
/// Which items of the report to list.
/// </summary>
/// <param name="Tab">The tab.</param>
/// <param name="Kind">Only items matched this way, or <see langword="null"/> for all.</param>
/// <param name="Changed">Only items the merge changed (<see langword="true"/>) or left as they were
/// (<see langword="false"/>), or <see langword="null"/> for all.</param>
/// <param name="Reason">Only unmatched items with this reason, or <see langword="null"/> for all. Skipped matches have
/// none; see <paramref name="Skipped"/>.</param>
/// <param name="Skipped">Only items the user skipped.</param>
public sealed record PackageImportItemFilter(
    PackageImportTab Tab,
    PackageMatchKind? Kind = null,
    bool? Changed = null,
    PackageUnmatchedReason? Reason = null,
    bool Skipped = false);

/// <summary>
/// What changed in the library's items since a metadata import ended. A removed tag or cleared value leaves no date, so
/// an item whose only change was one isn't counted as edited.
/// </summary>
/// <param name="EditedItems">
/// Items the user edited: values, tags, rejected tags, favorite, review, and matches or conflicts of the report resolved
/// later.
/// </param>
/// <param name="AnalysisResults">Completed analysis runs.</param>
/// <param name="ItemsAdded">Items added to the library since the import started.</param>
/// <param name="ItemsRemoved">Items removed from the library.</param>
public sealed record PackageImportItemChanges(int EditedItems, int AnalysisResults, int ItemsAdded, int ItemsRemoved);
