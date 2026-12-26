namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

/// <summary>
/// Opens a library package for import (E07-S09-T01): validates it (<see cref="ILibraryPackageValidator"/>), checks its
/// format version (D075), upgrades an older format on a copy, and hands out an <see cref="IOpenedLibraryPackage"/>
/// that the matching (T02) and the merge (T03) read. The user's file is never changed.
/// </summary>
public interface ILibraryPackageReader
{
    /// <summary>
    /// Opens a package read-only.
    /// </summary>
    /// <param name="packagePath">The package file.</param>
    /// <param name="cancellationToken">Cancellation token. Cancelling deletes an upgrade copy that was being made.</param>
    /// <returns>The opened package, or why it's refused.</returns>
    Task<LibraryPackageOpenResult> OpenAsync(string packagePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads what the import report's "Needs review" rows show of some package items (E07-S09-T04), from a package that
    /// was opened before, such as the report's copy. A package of the current major format isn't validated again, so
    /// reading a page of rows stays quick for a large package.
    /// </summary>
    /// <param name="packagePath">The package file.</param>
    /// <param name="import">The import it must be the package of (<see cref="PackageImport.IsOfPackageFrom"/>).</param>
    /// <param name="packageItemIds">The items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items found, by ID, or <see langword="null"/> when the package can't be read or is another one.</returns>
    Task<IReadOnlyDictionary<Guid, PackageItemDetails>?> ReadItemDetailsAsync(
        string packagePath,
        PackageImport import,
        IReadOnlyCollection<Guid> packageItemIds,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// What the package says about one of its items, for the review of its matches.
/// </summary>
/// <param name="TagCount">Its tags: the user's, the technical ones and the current analysis results', without the rejected.</param>
/// <param name="Description">Its description, the user's or else the current analysis result's.</param>
public sealed record PackageItemDetails(int TagCount, string? Description);

/// <summary>
/// The result of opening a package: either <see cref="Package"/> or the <see cref="Refusal"/>.
/// </summary>
public sealed record LibraryPackageOpenResult
{
    private LibraryPackageOpenResult(IOpenedLibraryPackage? package, LibraryPackageValidation validation)
    {
        Package = package;
        Validation = validation;
    }

    /// <summary>
    /// Gets the opened package; <see langword="null"/> when it's refused. The caller disposes it.
    /// </summary>
    public IOpenedLibraryPackage? Package { get; }

    /// <summary>
    /// Gets the validation that decided the result: of the upgraded copy when the package was upgraded, otherwise of the
    /// file itself.
    /// </summary>
    public LibraryPackageValidation Validation { get; }

    /// <summary>
    /// Gets the problem the user is told about (design E07-S09 2.1); <see langword="null"/> when the package opened.
    /// </summary>
    public LibraryPackageProblem? Refusal => Package is null ? Validation.FirstProblem : null;

    /// <summary>
    /// Gets the manifest, also of a refused package when it could be read: a refusal of another format names the
    /// writer's app version and format.
    /// </summary>
    public LibraryPackageManifest? Manifest => Validation.Manifest;

    /// <summary>
    /// Creates the result of an opened package.
    /// </summary>
    /// <param name="package">The package.</param>
    /// <returns>The result.</returns>
    public static LibraryPackageOpenResult Opened(IOpenedLibraryPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);

        return new(package, package.Validation);
    }

    /// <summary>
    /// Creates the result of a refused package.
    /// </summary>
    /// <param name="validation">The validation, with at least one problem.</param>
    /// <returns>The result.</returns>
    public static LibraryPackageOpenResult Refused(LibraryPackageValidation validation)
    {
        ArgumentNullException.ThrowIfNull(validation);
        if (validation.Problems.Count == 0)
        {
            throw new ArgumentException("A refused package has a problem.", nameof(validation));
        }

        return new(null, validation);
    }
}
