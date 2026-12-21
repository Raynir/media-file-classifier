namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

/// <summary>
/// Checks a library package before anything reads its data (E01-S09 reading rules): that it's a package, that this
/// app reads its format, and that it's intact. The writer's tests and the import (E07-S09) use it.
/// </summary>
public interface ILibraryPackageValidator
{
    /// <summary>
    /// Validates a package file without changing it.
    /// </summary>
    /// <param name="packagePath">The package file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The manifest, when it could be read, and the problems found; none means valid.</returns>
    Task<LibraryPackageValidation> ValidateAsync(string packagePath, CancellationToken cancellationToken = default);
}

/// <summary>
/// Why a package can't be imported. The first problem decides what the user is told (E01-S09 reading rules).
/// </summary>
public enum LibraryPackageProblemKind
{
    /// <summary>
    /// Not a SQLite file, a wrong <c>application_id</c>, or no manifest.
    /// </summary>
    NotAPackage,

    /// <summary>
    /// The manifest lacks a required key, or a value doesn't parse.
    /// </summary>
    InvalidManifest,

    /// <summary>
    /// A newer MAJOR format than this app reads.
    /// </summary>
    NewerFormat,

    /// <summary>
    /// An older MAJOR format that this app no longer reads.
    /// </summary>
    UnsupportedOlderFormat,

    /// <summary>
    /// <c>PRAGMA integrity_check</c> failed.
    /// </summary>
    Damaged,

    /// <summary>
    /// A row refers to a row that isn't in the package.
    /// </summary>
    BrokenReference,

    /// <summary>
    /// The number of items doesn't match the manifest.
    /// </summary>
    ItemCountMismatch,

    /// <summary>
    /// A table this format requires is missing.
    /// </summary>
    MissingTable,
}

/// <summary>
/// One problem with a package.
/// </summary>
/// <param name="Kind">What is wrong.</param>
/// <param name="Detail">Details for the log, in English.</param>
public sealed record LibraryPackageProblem(LibraryPackageProblemKind Kind, string Detail);

/// <summary>
/// A package's manifest, as typed values. Unknown keys stay in <see cref="Values"/>.
/// </summary>
/// <param name="FormatVersion">The format version.</param>
/// <param name="PackageId">The package's ID.</param>
/// <param name="CreatedAt">Export time.</param>
/// <param name="AppVersion">The writer's app version.</param>
/// <param name="AppPlatform">The writer's platform.</param>
/// <param name="SourceLibraryId">The source library's ID.</param>
/// <param name="SourceSchemaVersion">The source library's schema version, for diagnostics.</param>
/// <param name="Scope">What was exported.</param>
/// <param name="EmbeddingModels">Models whose embeddings are included.</param>
/// <param name="ItemCount">Number of items.</param>
/// <param name="Values">Every manifest key and value as stored.</param>
public sealed record LibraryPackageManifest(
    PackageFormatVersion FormatVersion,
    Guid PackageId,
    DateTimeOffset CreatedAt,
    string AppVersion,
    string AppPlatform,
    Guid SourceLibraryId,
    int SourceSchemaVersion,
    PackageScope Scope,
    IReadOnlyList<Guid> EmbeddingModels,
    int ItemCount,
    IReadOnlyDictionary<string, string> Values);

/// <summary>
/// The result of validating a package.
/// </summary>
/// <param name="Manifest">The manifest, when it could be read and parsed.</param>
/// <param name="Problems">What is wrong, in the order found; empty when the package is valid.</param>
public sealed record LibraryPackageValidation(LibraryPackageManifest? Manifest, IReadOnlyList<LibraryPackageProblem> Problems)
{
    /// <summary>
    /// Gets whether the package can be imported.
    /// </summary>
    public bool IsValid => Manifest is not null && Problems.Count == 0;
}
