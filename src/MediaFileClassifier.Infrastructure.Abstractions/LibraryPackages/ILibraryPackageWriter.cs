using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

/// <summary>
/// Writes an open library's metadata to a library package (E07-S08-T01, D074). The package is built next to the
/// destination and renamed onto it only when it's complete, so the destination never holds a partial package.
/// It holds no absolute machine paths and no secrets.
/// </summary>
public interface ILibraryPackageWriter
{
    /// <summary>
    /// Writes a package from one consistent snapshot of the library.
    /// </summary>
    /// <param name="options">What to export.</param>
    /// <param name="destinationPath">The package file to create or replace. Its folder must exist.</param>
    /// <param name="progress">Receives progress as items are written, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancellation token. A cancelled export leaves the destination as it was.</param>
    /// <returns>What was written.</returns>
    Task<LibraryPackageResult> WriteAsync(
        LibraryPackageOptions options,
        string destinationPath,
        IProgress<LibraryPackageProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// How far an export is.
/// </summary>
/// <param name="ItemsWritten">Items written with their data so far.</param>
/// <param name="ItemCount">Items the package will hold.</param>
public sealed record LibraryPackageProgress(int ItemsWritten, int ItemCount)
{
    /// <summary>
    /// Gets the share done, from 0 to 1.
    /// </summary>
    public double Fraction => ItemCount == 0 ? 1 : (double)ItemsWritten / ItemCount;
}

/// <summary>
/// What an export wrote.
/// </summary>
/// <param name="PackageId">The package's ID, as in its manifest.</param>
/// <param name="ItemCount">The number of items.</param>
/// <param name="EmbeddingModels">The models whose embeddings are included.</param>
/// <param name="SizeBytes">The package file's size.</param>
public sealed record LibraryPackageResult(
    Guid PackageId,
    int ItemCount,
    IReadOnlyList<Id<ModelRegistration>> EmbeddingModels,
    long SizeBytes);
