using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Matching;

namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

/// <summary>
/// A validated package in the format this app reads (E07-S09-T01). Item match keys are streamed (a package can hold
/// 100k items, about 1 GB), and the merge (T03) attaches <see cref="ReadPath"/> to the library and merges with SQL
/// (D074). Disposing deletes an upgrade copy.
/// </summary>
public interface IOpenedLibraryPackage : IAsyncDisposable
{
    /// <summary>
    /// Gets the file the user chose. It's never changed.
    /// </summary>
    string OriginalPath { get; }

    /// <summary>
    /// Gets the file to read: <see cref="OriginalPath"/>, or the upgraded copy in the app's cache folder. Open it
    /// read-only; it stays until the package is disposed.
    /// </summary>
    string ReadPath { get; }

    /// <summary>
    /// Gets the manifest of <see cref="ReadPath"/>. After an upgrade its format is the current major's.
    /// </summary>
    LibraryPackageManifest Manifest { get; }

    /// <summary>
    /// Gets the validation of <see cref="ReadPath"/>, which found no problems.
    /// </summary>
    LibraryPackageValidation Validation { get; }

    /// <summary>
    /// Gets the format the package was written in, before any upgrade.
    /// </summary>
    PackageFormatVersion SourceFormat { get; }

    /// <summary>
    /// Gets a value indicating whether an older format was upgraded on a copy ("This package is from an older version
    /// of the app (format {0}). It was upgraded for this import").
    /// </summary>
    bool WasUpgraded { get; }

    /// <summary>
    /// Gets a value indicating whether the package has a newer minor format of the current major: data this app
    /// doesn't know (tables, columns, enum values) is skipped, and the report says how much (D075).
    /// </summary>
    bool IsNewerMinor { get; }

    /// <summary>
    /// Reads the counts and the library facts of the summary step.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The summary.</returns>
    Task<LibraryPackageSummary> ReadSummaryAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the package's folders: their IDs and labels, never a machine path.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The folders, by label.</returns>
    Task<IReadOnlyList<PackageFolder>> ReadFoldersAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams the items' match keys in ID order, one connection per enumeration.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items.</returns>
    IAsyncEnumerable<PackageItem> ReadItemsAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// The package facts the summary step shows (design E07-S09 section 3).
/// </summary>
/// <param name="LibraryName">The source library's name.</param>
/// <param name="ActiveSearchModelId">The source library's active search model, if any.</param>
/// <param name="ItemCount">Items.</param>
/// <param name="FolderCount">Folders.</param>
/// <param name="CollectionCount">Collections.</param>
/// <param name="SavedSearchCount">Saved searches.</param>
/// <param name="EmbeddingCount">Embeddings, of every included model.</param>
public sealed record LibraryPackageSummary(
    string LibraryName,
    Guid? ActiveSearchModelId,
    int ItemCount,
    int FolderCount,
    int CollectionCount,
    int SavedSearchCount,
    long EmbeddingCount)
{
    /// <summary>
    /// Gets the models whose embeddings the package holds (the manifest's list).
    /// </summary>
    public IReadOnlyList<PackageEmbeddingModel> EmbeddingModels { get; init; } = [];
}

/// <summary>
/// A model whose embeddings a package holds.
/// </summary>
/// <param name="ProviderId">The provider.</param>
/// <param name="ModelName">The model's name.</param>
/// <param name="Version">Its version, if known.</param>
public sealed record PackageEmbeddingModel(string ProviderId, string ModelName, string? Version);

/// <summary>
/// A folder of a package.
/// </summary>
/// <param name="Id">The folder's ID in the source library.</param>
/// <param name="Label">The last segment of the source folder's path, e.g. <c>Photos</c>.</param>
public sealed record PackageFolder(Guid Id, string Label);

/// <summary>
/// What the matching (E07-S09-T02) needs of a package item.
/// </summary>
/// <param name="Id">The item's ID in the source library (D066).</param>
/// <param name="FolderId">Its folder's ID in the package.</param>
/// <param name="RelativePath">The <c>/</c>-separated path under the folder.</param>
/// <param name="MediaType">The media type; <see langword="null"/> when a newer minor format wrote a type this app
/// doesn't know (such an item is skipped and counted, D075).</param>
/// <param name="SizeBytes">File size.</param>
/// <param name="FileCreatedAt">File creation time.</param>
/// <param name="FileModifiedAt">File modification time.</param>
/// <param name="Hashes">Fingerprint, content hash and perceptual hash; each may be missing.</param>
public sealed record PackageItem(
    Guid Id,
    Guid FolderId,
    string RelativePath,
    MediaType? MediaType,
    long SizeBytes,
    DateTimeOffset FileCreatedAt,
    DateTimeOffset FileModifiedAt,
    FileHashes Hashes)
{
    /// <summary>
    /// Gets the file name: the last segment of <see cref="RelativePath"/>.
    /// </summary>
    public string FileName => RelativePath[(RelativePath.LastIndexOf('/') + 1)..];

    /// <summary>
    /// Gets the facts the file matching service (E01-S06-T05) takes.
    /// </summary>
    /// <returns>The facts, or <see langword="null"/> when the media type is unknown.</returns>
    public FileFacts? ToFileFacts() => MediaType is { } type ? new FileFacts(FileName, type, SizeBytes, FileModifiedAt, Hashes) : null;
}
