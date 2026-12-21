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
}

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
