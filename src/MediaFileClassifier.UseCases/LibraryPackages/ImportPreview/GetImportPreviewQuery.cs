using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportPreview;

/// <summary>
/// Checks a package and says what importing it into the open library would do: the first two steps of the import
/// dialog (design E07-S09 sections 2 and 3). Nothing changes, and the package is closed again before the answer.
/// </summary>
/// <param name="PackagePath">The package file.</param>
public sealed record GetImportPreviewQuery(string PackagePath) : IRequest<ImportPreview>;

/// <summary>
/// The answer to <see cref="GetImportPreviewQuery"/>.
/// </summary>
/// <param name="Summary">What the import would do; <see langword="null"/> when it can't be done.</param>
/// <param name="Refusal">Why the package is refused; <see langword="null"/> when it isn't.</param>
/// <param name="Manifest">The manifest, also of a refused package when it could be read.</param>
/// <remarks>All three are <see langword="null"/> when no library is open.</remarks>
public sealed record ImportPreview(
    ImportPreviewSummary? Summary = null,
    LibraryPackageProblem? Refusal = null,
    LibraryPackageManifest? Manifest = null);

/// <summary>
/// The facts of the summary step.
/// </summary>
/// <param name="Package">Counts and names from the package.</param>
/// <param name="SourceFormat">The format the package was written in.</param>
/// <param name="WasUpgraded">Whether an older format was upgraded on a copy.</param>
/// <param name="IsNewerMinor">Whether the package holds data this app doesn't know.</param>
/// <param name="SameLibrary">Whether the package was exported from the open library.</param>
/// <param name="LibraryName">The open library's name.</param>
/// <param name="LibraryItemCount">The open library's items; an import into none isn't possible.</param>
/// <param name="BackupBytes">About how large the backup made before the import will be.</param>
/// <param name="BackupsDirectory">Where the backup is made.</param>
/// <param name="MissingModels">Models of the package's embeddings that aren't installed, so those items are queued for
/// new embeddings.</param>
public sealed record ImportPreviewSummary(
    LibraryPackageSummary Package,
    PackageFormatVersion SourceFormat,
    bool WasUpgraded,
    bool IsNewerMinor,
    bool SameLibrary,
    string LibraryName,
    int LibraryItemCount,
    long BackupBytes,
    string BackupsDirectory,
    IReadOnlyList<PackageEmbeddingModel> MissingModels);

/// <summary>
/// Handles <see cref="GetImportPreviewQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="reader">Opens packages.</param>
/// <param name="support">Knows which models are installed.</param>
/// <param name="logger">Logger.</param>
public sealed class GetImportPreviewQueryHandler(
    ILibrarySession session,
    ILibraryPackageReader reader,
    PackageMergeSupport support,
    ILogger<GetImportPreviewQueryHandler> logger) : IRequestHandler<GetImportPreviewQuery, ImportPreview>
{
    /// <inheritdoc />
    public async Task<ImportPreview> Handle(GetImportPreviewQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PackagePath);

        if (session.Current is not { } library)
        {
            return new();
        }

        var opened = await reader.OpenAsync(Path.GetFullPath(request.PackagePath), cancellationToken).ConfigureAwait(false);
        if (opened.Package is null)
        {
            return new(Refusal: opened.Refusal, Manifest: opened.Manifest);
        }

        await using var package = opened.Package;
        LibraryPackageSummary summary;
        try
        {
            summary = await package.ReadSummaryAsync(cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031
        catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
#pragma warning restore CA1031
        {
            // Validated a moment ago: the file went away or changed, or a row the check doesn't cover is wrong.
            logger.LogWarning(exception, "Couldn't read the summary of a package");
            var kind = exception is InvalidDataException ? LibraryPackageProblemKind.Damaged : LibraryPackageProblemKind.Unreadable;
            return new(Refusal: new(kind, exception.Message), Manifest: package.Manifest);
        }

        var installed = await support.GetInstalledModelsAsync(cancellationToken).ConfigureAwait(false);
        var missing = summary.EmbeddingModels
            .Where(model => !installed.Any(own => SearchModels.SameModel(own.ProviderId, own.ModelName, own.Version, model.ProviderId, model.ModelName, model.Version)))
            .ToList();
        var items = await library.Items.CountAsync(MediaItemFilter.All, cancellationToken).ConfigureAwait(false);
        var space = await library.Maintenance.GetSpaceAsync(cancellationToken).ConfigureAwait(false);
        return new(
            new ImportPreviewSummary(
                summary,
                package.SourceFormat,
                package.WasUpgraded,
                package.IsNewerMinor,
                package.Manifest.SourceLibraryId == library.Library.Id.Value,
                library.Library.Name,
                items,
                // VACUUM INTO leaves the free pages out.
                Math.Max(0, space.FileBytes - space.FreeBytes),
                library.Layout.BackupsDirectory,
                missing),
            Manifest: package.Manifest);
    }
}
