using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

/// <summary>
/// The last metadata import into the library (E07-S09, D935): the header of its stored report. A library keeps one
/// report; a new import replaces it.
/// </summary>
public sealed record PackageImport
{
    /// <summary>Gets the import's ID, new for every import.</summary>
    public required Guid Id { get; init; }

    /// <summary>Gets the file name of the package the user chose, without its folder.</summary>
    public required string PackageName { get; init; }

    /// <summary>Gets the package's size in bytes, which its copy in the library (DNEW-3) has too.</summary>
    public required long PackageSize { get; init; }

    /// <summary>Gets when the package was exported.</summary>
    public required DateTimeOffset PackageCreatedAt { get; init; }

    /// <summary>
    /// Tells whether a package with this export time is the imported one. A restore brings back an older report, but not
    /// its package copy, and two packages can have the same size (MFC-365).
    /// </summary>
    /// <param name="createdAt">The export time in the package's manifest.</param>
    /// <returns><see langword="true"/> for the same time to the millisecond, which is what the library stores.</returns>
    public bool IsOfPackageFrom(DateTimeOffset createdAt) =>
        createdAt.ToUnixTimeMilliseconds() == PackageCreatedAt.ToUnixTimeMilliseconds();

    /// <summary>Gets when the import started.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>
    /// Gets when the merge was finished. Changes after it are lost by Undo, and Undo expires 14 days after it (D931).
    /// </summary>
    public required DateTimeOffset FinishedAt { get; init; }

    /// <summary>
    /// Gets the file name of the pre-import backup in the library's <c>backups</c> folder, for Undo (D931), or
    /// <see langword="null"/> when it was deleted. It's a name, not a path, because a library can be moved.
    /// </summary>
    public string? BackupFileName { get; init; }

    /// <summary>Gets when Undo ends even without a later import (D931).</summary>
    public DateTimeOffset UndoExpiresAt => FinishedAt + UndoPeriod;

    /// <summary>Gets how long an import can be undone.</summary>
    public static TimeSpan UndoPeriod { get; } = TimeSpan.FromDays(14);

    /// <summary>Gets what else the import did, for the report's footer.</summary>
    public required PackageImportSummary Summary { get; init; }
}

/// <summary>
/// What an import did besides the items, for the report's footer. It's stored as JSON, so a new number needs no
/// schema change; a missing one reads as its default.
/// </summary>
public sealed record PackageImportSummary
{
    /// <summary>Gets the rows skipped because this app doesn't know their values (a newer minor format, D075).</summary>
    public int SkippedRows { get; init; }

    /// <summary>Gets what happened to the collections and saved searches.</summary>
    public PackageLibraryDataResult LibraryData { get; init; } = new();

    /// <summary>Gets the number of matches whose embeddings came in.</summary>
    public int EmbeddedCount { get; init; }

    /// <summary>Gets the number of embeddings in the package; 0 means it was exported without them.</summary>
    public long PackageEmbeddingCount { get; init; }

    /// <summary>Gets the models whose embeddings weren't imported, because they aren't installed here (D934).</summary>
    public IReadOnlyList<string> UnavailableModels { get; init; } = [];

    /// <summary>Gets the number of items queued for new embeddings (D934).</summary>
    public int QueuedToEmbed { get; init; }

    /// <summary>Gets the name of the search model at the import, or <see langword="null"/> when none was installed.</summary>
    public string? SearchModel { get; init; }

    /// <summary>
    /// Gets the models whose embeddings were imported, so the report can say when search uses another one.
    /// </summary>
    public IReadOnlyList<string> ImportedModels { get; init; } = [];

    /// <summary>
    /// Gets how many items the library had when the import ended, so the Undo dialog can count the removed ones. The
    /// report store fills it in.
    /// </summary>
    public int? ItemCount { get; init; }

    /// <summary>
    /// Gets a fingerprint of every collection as the import left it, by collection ID, so the Undo dialog can count the
    /// changed ones: collections have no dates of change.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Collections { get; init; }

    /// <summary>
    /// Gets a fingerprint of every custom field with its choices as the import left it, by field ID, for the same count.
    /// </summary>
    public IReadOnlyDictionary<string, string>? CustomFields { get; init; }
}

/// <summary>
/// A package item in the stored report: its facts, as the package has them, and how it matched.
/// </summary>
public sealed record PackageImportItem
{
    /// <summary>Gets the item's ID in the package.</summary>
    public required Guid PackageItemId { get; init; }

    /// <summary>Gets the label of its package folder.</summary>
    public required string FolderLabel { get; init; }

    /// <summary>Gets its <c>/</c>-separated path under the folder.</summary>
    public required string RelativePath { get; init; }

    /// <summary>Gets the media type, or <see langword="null"/> for one this app doesn't know.</summary>
    public MediaType? MediaType { get; init; }

    /// <summary>Gets the file size.</summary>
    public required long SizeBytes { get; init; }

    /// <summary>Gets the file creation time.</summary>
    public required DateTimeOffset FileCreatedAt { get; init; }

    /// <summary>Gets the file modification time.</summary>
    public required DateTimeOffset FileModifiedAt { get; init; }

    /// <summary>Gets what the matching found. It stays as it was; the user's choice is in <see cref="Decision"/>.</summary>
    public required PackageMatchOutcome Outcome { get; init; }

    /// <summary>Gets how the item matched.</summary>
    public required PackageMatchKind Kind { get; init; }

    /// <summary>Gets why an unmatched item has no match.</summary>
    public PackageUnmatchedReason? Reason { get; init; }

    /// <summary>Gets the similarity of the best look-alike, 0–100.</summary>
    public int? Similarity { get; init; }

    /// <summary>Gets the user's decision for an item that needs review.</summary>
    public PackageItemDecision Decision { get; init; }

    /// <summary>Gets when the user decided.</summary>
    public DateTimeOffset? DecidedAt { get; init; }

    /// <summary>Gets the file name: the last segment of <see cref="RelativePath"/>.</summary>
    public string FileName => RelativePath[(RelativePath.LastIndexOf('/') + 1)..];
}

/// <summary>
/// The user's decision for a match that needs review (D930). The report stores the numbers: don't renumber them.
/// </summary>
public enum PackageItemDecision
{
    /// <summary>Not decided.</summary>
    None = 0,

    /// <summary>Merged after the user confirmed the match.</summary>
    Merge = 1,

    /// <summary>The user skipped the match, so the item is listed as unmatched.</summary>
    Skip = 2,
}

/// <summary>
/// A library item that a package item matched, and what the merge changed on it. The library item may be gone since.
/// </summary>
public sealed record PackageImportMatch
{
    /// <summary>Gets the package item.</summary>
    public required Guid PackageItemId { get; init; }

    /// <summary>Gets the library item.</summary>
    public required Id<MediaItem> ItemId { get; init; }

    /// <summary>Gets the position among the package item's matches, best first, from 0.</summary>
    public required int Rank { get; init; }

    /// <summary>Gets the similarity of a look-alike, 0–100.</summary>
    public int? Similarity { get; init; }

    /// <summary>Gets what the merge changed; nothing for a match that isn't merged.</summary>
    public PackageItemChangeKinds Changes { get; init; }

    /// <summary>Gets the user values that were added.</summary>
    public IReadOnlyList<DescriptiveField> Fields { get; init; } = [];

    /// <summary>Gets the number of user tags added.</summary>
    public int TagsAdded { get; init; }

    /// <summary>Gets the number of collections the item was added to.</summary>
    public int CollectionsAdded { get; init; }
}

/// <summary>
/// A stored conflict (D935), with the user's choice.
/// </summary>
public sealed record PackageImportConflict
{
    /// <summary>Gets the conflict's number in the report; 0 until it's stored.</summary>
    public long Id { get; init; }

    /// <summary>Gets the package item the incoming value comes from.</summary>
    public required Guid PackageItemId { get; init; }

    /// <summary>Gets the library item.</summary>
    public required Id<MediaItem> ItemId { get; init; }

    /// <summary>Gets what is in conflict.</summary>
    public required PackageConflictKind Kind { get; init; }

    /// <summary>Gets the field, for a user value.</summary>
    public DescriptiveField? Field { get; init; }

    /// <summary>Gets the tag, for a tag.</summary>
    public TagName? Tag { get; init; }

    /// <summary>Gets the library's custom field, for a custom field value.</summary>
    public Id<CustomField>? CustomFieldId { get; init; }

    /// <summary>Gets the incoming user value, or <see cref="CustomFieldValue.ToLogValue"/> of a custom field value.</summary>
    public FieldValue? Incoming { get; init; }

    /// <summary>Gets the incoming mark; see <see cref="PackageMergeConflict.IncomingFlag"/>.</summary>
    public bool? IncomingFlag { get; init; }

    /// <summary>Gets the incoming review outcome.</summary>
    public ReviewOutcome? IncomingOutcome { get; init; }

    /// <summary>Gets when the incoming side changed it, when known.</summary>
    public DateTimeOffset? IncomingChangedAt { get; init; }

    /// <summary>Gets the incoming tag's form in the other language, for a tag.</summary>
    public string? IncomingOtherForm { get; init; }

    /// <summary>Gets a value indicating whether <see cref="IncomingOtherForm"/> was derived from the dictionary.</summary>
    public bool? IncomingIsOtherFormDerived { get; init; }

    /// <summary>Gets the user's choice.</summary>
    public PackageConflictDecision Decision { get; init; }

    /// <summary>Gets when the user chose.</summary>
    public DateTimeOffset? DecidedAt { get; init; }

    /// <summary>
    /// Makes the stored form of a merge's conflict.
    /// </summary>
    /// <param name="conflict">The conflict.</param>
    /// <returns>The undecided conflict.</returns>
    public static PackageImportConflict From(PackageMergeConflict conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);

        return new PackageImportConflict
        {
            PackageItemId = conflict.PackageItemId,
            ItemId = conflict.TargetItemId,
            Kind = conflict.Kind,
            Field = conflict.Field,
            Tag = conflict.Tag,
            CustomFieldId = conflict.CustomFieldId,
            Incoming = conflict.Incoming,
            IncomingFlag = conflict.IncomingFlag,
            IncomingOutcome = conflict.IncomingOutcome,
            IncomingChangedAt = conflict.IncomingChangedAt,
            IncomingOtherForm = conflict.IncomingOtherForm,
            IncomingIsOtherFormDerived = conflict.IncomingOtherForm is null ? null : conflict.IncomingIsOtherFormDerived,
        };
    }

    /// <summary>
    /// Gets the conflict as <see cref="ILibraryPackageMerger.TakeIncomingAsync"/> takes it.
    /// </summary>
    /// <returns>The conflict.</returns>
    public PackageMergeConflict ToMergeConflict() =>
        new(ItemId, PackageItemId, Kind, Field, Tag, Incoming, IncomingFlag, IncomingOutcome, IncomingChangedAt, IncomingOtherForm, IncomingIsOtherFormDerived ?? false, CustomFieldId);
}

/// <summary>
/// The user's choice for a conflict (D935). The report stores the numbers: don't renumber them.
/// </summary>
public enum PackageConflictDecision
{
    /// <summary>Not decided: the library's value stays.</summary>
    None = 0,

    /// <summary>The user kept the library's value.</summary>
    KeepLibrary = 1,

    /// <summary>The incoming value was taken.</summary>
    TakeIncoming = 2,
}
