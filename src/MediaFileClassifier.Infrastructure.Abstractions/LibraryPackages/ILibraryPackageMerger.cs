using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

/// <summary>
/// Merges the metadata of matched package items into the open library (E07-S09-T03), by the final merge rules in
/// <c>docs/library-package-format.md</c>. Each call is one write transaction (user's choice, 2026-12-21): a
/// cancel or a failure rolls it back, so the library stays as it was. The import merges in one call; matches confirmed
/// later are merged in parts, one call each.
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
    /// <param name="operation">The operation the change belongs to, for the edit history.</param>
    /// <param name="options">Whether to merge the library's own data too, and which embeddings to take.</param>
    /// <param name="progress">Gets the number of pairs merged so far, now and then.</param>
    /// <param name="cancellationToken">Cancels the merge, which rolls it back.</param>
    /// <returns>What changed, and the conflicts for the report.</returns>
    Task<PackageMergeResult> MergeAsync(
        string packagePath,
        IReadOnlyList<PackageMergePair> pairs,
        MetadataOperation operation,
        PackageMergeOptions? options = null,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes the incoming value of conflicts the user decided for (D935), in one write transaction. It's the user's
    /// action, so the values count as changed now, like an edit.
    /// </summary>
    /// <param name="conflicts">The conflicts whose incoming value replaces the library's.</param>
    /// <param name="operation">The operation the change belongs to, for the edit history.</param>
    /// <param name="cancellationToken">Cancels the write, which rolls it back.</param>
    /// <returns>The library items that changed; an item no longer in the library is left out.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> TakeIncomingAsync(
        IReadOnlyList<PackageMergeConflict> conflicts,
        MetadataOperation operation,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// A package item and the library item its metadata merges into.
/// </summary>
/// <param name="PackageItemId">The item's ID in the package.</param>
/// <param name="TargetItemId">The library item.</param>
public sealed record PackageMergePair(Guid PackageItemId, Id<MediaItem> TargetItemId)
{
    /// <summary>
    /// Gets a value indicating whether the package item is of a RAW file hidden behind the library item (MFC-675). The facts
    /// of its file and its review state aren't taken: they are of the other file.
    /// </summary>
    public bool IsOfHiddenFile { get; init; }

    /// <summary>
    /// Gets a value indicating whether another package item goes first for this library item, so this one only adds what is
    /// missing and makes no conflicts.
    /// </summary>
    public bool FillsOnly { get; init; }
}

/// <summary>
/// How a merge treats what isn't an item's own metadata.
/// </summary>
public sealed record PackageMergeOptions
{
    /// <summary>
    /// Gets whether every collection and saved search of the package is merged, as the import does. Otherwise, for
    /// matches confirmed later, only the collections the merged items are in.
    /// </summary>
    public bool IncludeLibraryData { get; init; } = true;

    /// <summary>
    /// Gets whether a model is installed on this device: embeddings of other models aren't imported (D934).
    /// </summary>
    public Func<ModelRegistration, bool> IsInstalled { get; init; } = _ => false;

    /// <summary>
    /// Gets whether a model is the one search uses, or <see langword="null"/> when no search model is installed. Merged
    /// items without its embeddings are returned, to be embedded again (D934).
    /// </summary>
    public Func<ModelRegistration, bool>? IsSearchModel { get; init; }

    /// <summary>
    /// Gets whether a name belongs to a built-in field, so a custom field can't have it.
    /// </summary>
    public Func<string, bool> IsBuiltInFieldName { get; init; } = _ => false;

    /// <summary>
    /// Gets how a saved search's filters are rewritten for this library, from the package's filters and the library's
    /// ID of each collection, custom field and choice of the package; by default they stay as they are.
    /// </summary>
    public Func<string, IReadOnlyDictionary<Guid, Guid>, PackageFilterMapping> MapFilters { get; init; } = (filters, _) => new(filters, 0);

    /// <summary>
    /// Gets what is called when everything is merged, right before the transaction commits. If it throws, the merge is
    /// rolled back; after it returns, cancelling has no effect.
    /// </summary>
    public Action? Committing { get; init; }

    /// <summary>
    /// Gets how the merge is recorded in the import's report, or <see langword="null"/> to leave the report alone, as the
    /// import does, which writes its own.
    /// </summary>
    public PackageMergeDecision? Decision { get; init; }
}

/// <summary>
/// Stores the decision to merge in the import's report, in the same transaction as the merge: a merged item is never left
/// open in the report, whatever happens after the commit (MFC-1202).
/// </summary>
/// <param name="At">When the user decided.</param>
/// <param name="ForReport">Completes what the merge did before it's stored and returned, or <see langword="null"/>.</param>
public sealed record PackageMergeDecision(DateTimeOffset At, Func<PackageMergeResult, PackageMergeResult>? ForReport = null);

/// <summary>
/// A saved search's filters rewritten for the library.
/// </summary>
/// <param name="FiltersJson">The filters, or <see langword="null"/> when none is left.</param>
/// <param name="Dropped">How many folders and collections of the filters aren't in this library.</param>
public sealed record PackageFilterMapping(string? FiltersJson, int Dropped);

/// <summary>
/// What a merge did.
/// </summary>
/// <param name="MergedCount">Pairs merged. A pair whose library item is gone or was removed meanwhile isn't.</param>
/// <param name="Changes">What changed, one per pair that changed something.</param>
/// <param name="Conflicts">Values where both sides differ and neither is newer; the library's value stays.</param>
/// <param name="SkippedRows">Rows with a value this app doesn't know (a newer minor format, D075).</param>
public sealed record PackageMergeResult(
    int MergedCount,
    IReadOnlyList<PackageItemChange> Changes,
    IReadOnlyList<PackageMergeConflict> Conflicts,
    int SkippedRows)
{
    /// <summary>
    /// Gets what happened to the collections and saved searches.
    /// </summary>
    public PackageLibraryDataResult LibraryData { get; init; } = new();

    /// <summary>
    /// Gets the number of pairs whose embeddings came in.
    /// </summary>
    public int EmbeddedCount { get; init; }

    /// <summary>
    /// Gets the names of the models whose embeddings weren't imported, because they aren't installed here.
    /// </summary>
    public IReadOnlyList<string> UnavailableModels { get; init; } = [];

    /// <summary>
    /// Gets the merged items without an embedding of the search model, to be embedded again.
    /// </summary>
    public IReadOnlyList<Id<MediaItem>> ItemsToEmbed { get; init; } = [];

    /// <summary>
    /// Gets the items that got the package's keyframes. Their pictures aren't in the package, so they're still to be made.
    /// </summary>
    public IReadOnlyList<Id<MediaItem>> ItemsWithNewKeyframes { get; init; } = [];

    /// <summary>
    /// Gets the package items merged into at least one library item, also when that changed nothing. With
    /// <see cref="PackageMergeOptions.Decision"/>, these are the ones decided in the report.
    /// </summary>
    public IReadOnlyList<Guid> MergedPackageItemIds { get; init; } = [];

    /// <summary>
    /// Gets the library items whose data the merge changed.
    /// </summary>
    public IReadOnlyList<Id<MediaItem>> ChangedItemIds => [.. Changes.Select(change => change.TargetItemId).Distinct()];

    /// <summary>
    /// Gets the library items the merge sent back to Unreviewed, because their effective values changed (D021).
    /// </summary>
    public IReadOnlyList<Id<MediaItem>> ReturnedToReview =>
        [.. Changes.Where(change => change.Kinds.HasFlag(PackageItemChangeKinds.ReturnedToReview)).Select(change => change.TargetItemId).Distinct()];
}

/// <summary>
/// What a merge changed on a library item, for the report's Matched tab.
/// </summary>
/// <param name="PackageItemId">The package item.</param>
/// <param name="TargetItemId">The library item.</param>
/// <param name="Kinds">What changed.</param>
/// <param name="Fields">The user values that were added.</param>
/// <param name="TagsAdded">The user tags that were added.</param>
/// <param name="CollectionsAdded">The collections the item was added to.</param>
public sealed record PackageItemChange(
    Guid PackageItemId,
    Id<MediaItem> TargetItemId,
    PackageItemChangeKinds Kinds,
    IReadOnlyList<DescriptiveField> Fields,
    int TagsAdded = 0,
    int CollectionsAdded = 0);

/// <summary>
/// What a merge can change on an item. The report stores the numbers: don't renumber them.
/// </summary>
[Flags]
public enum PackageItemChangeKinds
{
    /// <summary>Nothing changed.</summary>
    None = 0,

    /// <summary>A user value was added.</summary>
    UserValues = 1,

    /// <summary>A user tag was added or removed, or a removed tag's tombstone was.</summary>
    Tags = 2,

    /// <summary>An AI run was applied or rejected, with its transcript if it has one.</summary>
    AiResults = 4,

    /// <summary>The favorite mark changed.</summary>
    Favorite = 8,

    /// <summary>The review status or outcome was taken from the package.</summary>
    ReviewStatus = 16,

    /// <summary>The item went back to Unreviewed, because its effective values changed (D021).</summary>
    ReturnedToReview = 32,

    /// <summary>Technical metadata, technical values or keyframes were added.</summary>
    Technical = 64,

    /// <summary>Embeddings were added.</summary>
    Embeddings = 128,

    /// <summary>The item was added to a collection.</summary>
    Collections = 256,

    /// <summary>A custom field value was added.</summary>
    CustomFields = 512,
}

/// <summary>
/// What a merge did to the collections and saved searches, for the report's footer.
/// </summary>
public sealed record PackageLibraryDataResult
{
    /// <summary>Gets the collections created.</summary>
    public int CollectionsAdded { get; init; }

    /// <summary>Gets the package collections that matched one of the library's.</summary>
    public int CollectionsMatched { get; init; }

    /// <summary>Gets the matched collections that kept the library's different name.</summary>
    public int CollectionsKeptName { get; init; }

    /// <summary>Gets the saved searches added.</summary>
    public int SavedSearchesAdded { get; init; }

    /// <summary>Gets the added saved searches that got another name, because theirs was in use (DNEW-5).</summary>
    public int SavedSearchesRenamed { get; init; }

    /// <summary>Gets the saved searches that differ on both sides and kept the library's version.</summary>
    public int SavedSearchesKept { get; init; }

    /// <summary>Gets the "find similar" searches left out because none of their items matched (DNEW-7).</summary>
    public int SavedSearchesSkipped { get; init; }

    /// <summary>Gets the added saved searches that lost a folder or collection of their filters.</summary>
    public int SavedSearchesWithDroppedFilters { get; init; }

    /// <summary>Gets the custom fields added.</summary>
    public int CustomFieldsAdded { get; init; }

    /// <summary>Gets the added custom fields that got another name, because theirs is in use with another type or unit.</summary>
    public int CustomFieldsRenamed { get; init; }

    /// <summary>Gets the package's custom fields that joined one of the library's.</summary>
    public int CustomFieldsMatched { get; init; }

    /// <summary>Gets the choices added to the library's own custom fields.</summary>
    public int CustomFieldChoicesAdded { get; init; }
}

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
/// <param name="IncomingOtherForm">The incoming tag's form in the other language, for a taken <see cref="PackageConflictKind.Tag"/>;
/// missing when it has none or the conflict was stored before the forms were.</param>
/// <param name="IncomingIsOtherFormDerived">Whether <paramref name="IncomingOtherForm"/> was derived from the dictionary.</param>
/// <param name="CustomFieldId">The library's custom field, for a custom field value; <paramref name="Incoming"/> is then its <see cref="CustomFieldValue.ToLogValue"/>.</param>
public sealed record PackageMergeConflict(
    Id<MediaItem> TargetItemId,
    Guid PackageItemId,
    PackageConflictKind Kind,
    DescriptiveField? Field = null,
    TagName? Tag = null,
    FieldValue? Incoming = null,
    bool? IncomingFlag = null,
    ReviewOutcome? IncomingOutcome = null,
    DateTimeOffset? IncomingChangedAt = null,
    string? IncomingOtherForm = null,
    bool IncomingIsOtherFormDerived = false,
    Id<CustomField>? CustomFieldId = null);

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

    /// <summary>
    /// A custom field value that differs on both sides.
    /// </summary>
    CustomField,
}
