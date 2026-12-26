using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediatR;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportReport;

/// <summary>
/// Reads the package's tag counts and descriptions for a page of the report's "Needs review" rows (E07-S09-T04), from
/// the report's copy of the package.
/// </summary>
/// <param name="PackageItemIds">The rows' package items.</param>
public sealed record GetPackageReviewDetailsQuery(IReadOnlyCollection<Guid> PackageItemIds) : IRequest<PackageReviewDetails>;

/// <summary>
/// The package's side of a page of review rows.
/// </summary>
/// <param name="Outcome">Whether the package could be read; <see cref="ResolveImport.PackageResolveOutcome.Done"/> when
/// it could, otherwise why not, with the same values a merge of these rows would give.</param>
/// <param name="Items">The items found, by package item ID; empty unless the package could be read.</param>
public sealed record PackageReviewDetails(
    ResolveImport.PackageResolveOutcome Outcome,
    IReadOnlyDictionary<Guid, PackageItemDetails> Items)
{
    internal static PackageReviewDetails Failed(ResolveImport.PackageResolveOutcome outcome) =>
        new(outcome, new Dictionary<Guid, PackageItemDetails>());
}

/// <summary>
/// Handles <see cref="GetPackageReviewDetailsQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="reader">Reads the package, or <c>null</c> where packages can't be read.</param>
public sealed class GetPackageReviewDetailsQueryHandler(ILibrarySession session, ILibraryPackageReader? reader = null)
    : IRequestHandler<GetPackageReviewDetailsQuery, PackageReviewDetails>
{
    /// <inheritdoc />
    public async Task<PackageReviewDetails> Handle(GetPackageReviewDetailsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // No import starts while the copy is open: a finishing import couldn't replace it.
        await ResolveImport.PackageResolveLock.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ResolveImport.PackageResolveLock.Gate.Release();
        }
    }

    private async Task<PackageReviewDetails> ReadAsync(GetPackageReviewDetailsQuery request, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library || reader is null)
        {
            return PackageReviewDetails.Failed(ResolveImport.PackageResolveOutcome.Unavailable);
        }

        var unfinished = await library.Jobs.GetUnfinishedJobsAsync(cancellationToken).ConfigureAwait(false);
        if (unfinished.Any(job => job.Type == PackageImportJobs.Job))
        {
            return PackageReviewDetails.Failed(ResolveImport.PackageResolveOutcome.ImportRunning);
        }

        if (await library.ImportReport.GetAsync(cancellationToken).ConfigureAwait(false) is not { } overview)
        {
            return PackageReviewDetails.Failed(ResolveImport.PackageResolveOutcome.NoReport);
        }

        var copy = new FileInfo(library.Layout.ImportedPackagePath);
        if (!copy.Exists)
        {
            return PackageReviewDetails.Failed(ResolveImport.PackageResolveOutcome.PackageCopyMissing);
        }

        if (copy.Length != overview.Import.PackageSize
            || await reader.ReadItemDetailsAsync(copy.FullName, overview.Import, request.PackageItemIds, cancellationToken).ConfigureAwait(false) is not { } items)
        {
            return PackageReviewDetails.Failed(ResolveImport.PackageResolveOutcome.PackageCopyChanged);
        }

        return new(ResolveImport.PackageResolveOutcome.Done, items);
    }
}
