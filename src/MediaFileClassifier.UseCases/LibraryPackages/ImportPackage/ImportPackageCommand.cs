using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

/// <summary>
/// Imports a library package's metadata into the open library as a background job (E07-S09-T03, D932): one work item, at
/// user-action priority. Its progress is in <see cref="PackageImports"/> and its report in the library's import report.
/// </summary>
/// <param name="PackagePath">The package file. It's never changed.</param>
public sealed record ImportPackageCommand(string PackagePath) : IRequest<ImportPackageResult>;

/// <summary>
/// What <see cref="ImportPackageCommand"/> did.
/// </summary>
/// <param name="Outcome">Whether the import started, and why not.</param>
/// <param name="JobId">The import's job, when it started.</param>
/// <param name="Refusal">Why the package was refused, when it was.</param>
public sealed record ImportPackageResult(ImportPackageOutcome Outcome, Id<ProcessingJob>? JobId = null, LibraryPackageProblem? Refusal = null);

/// <summary>
/// Whether an import started.
/// </summary>
public enum ImportPackageOutcome
{
    /// <summary>
    /// The import job is queued.
    /// </summary>
    Started,

    /// <summary>
    /// Another metadata import of the library is unfinished, or matches of its report are being merged.
    /// </summary>
    Busy,

    /// <summary>
    /// The library has no items to match with (D932).
    /// </summary>
    EmptyLibrary,

    /// <summary>
    /// The package can't be imported; <see cref="ImportPackageResult.Refusal"/> says why.
    /// </summary>
    PackageRefused,

    /// <summary>
    /// No library is open, or processing isn't available.
    /// </summary>
    Unavailable,
}

/// <summary>
/// Job and stage keys of the package import.
/// </summary>
public static class PackageImportJobs
{
    /// <summary>
    /// The job type.
    /// </summary>
    public const string Job = "package.import";

    /// <summary>
    /// The stage that imports the package; its payload is the request's ID in <see cref="PackageImports"/>.
    /// </summary>
    public const string Stage = "package.import.merge";
}

/// <summary>
/// Handles <see cref="ImportPackageCommand"/>.
/// </summary>
/// <param name="imports">Keeps the request for the job.</param>
/// <param name="reader">Checks the package.</param>
/// <param name="logger">Logger.</param>
/// <param name="jobs">The job system, or <c>null</c> where there's none.</param>
public sealed class ImportPackageCommandHandler(
    PackageImports imports,
    ILibraryPackageReader reader,
    ILogger<ImportPackageCommandHandler> logger,
    IJobSystem? jobs = null) : IRequestHandler<ImportPackageCommand, ImportPackageResult>
{
    /// <summary>
    /// Makes the busy check and the enqueue one step, so two quick clicks don't queue two imports.
    /// </summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <inheritdoc />
    public async Task<ImportPackageResult> Handle(ImportPackageCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PackagePath);

        if (jobs?.Current is not { } scheduler)
        {
            return new(ImportPackageOutcome.Unavailable);
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var resolving = false;
        try
        {
            // Matches of the last report are being merged: the backup would miss them.
            resolving = !await ResolveImport.PackageResolveLock.Gate.WaitAsync(0, cancellationToken).ConfigureAwait(false);
            if (resolving)
            {
                return new(ImportPackageOutcome.Busy);
            }

            var library = scheduler.Library;
            var unfinished = await library.Jobs.GetUnfinishedJobsAsync(cancellationToken).ConfigureAwait(false);
            if (unfinished.Any(job => job.Type == PackageImportJobs.Job))
            {
                return new(ImportPackageOutcome.Busy);
            }

            if (await library.Items.CountAsync(MediaItemFilter.All, cancellationToken).ConfigureAwait(false) == 0)
            {
                return new(ImportPackageOutcome.EmptyLibrary);
            }

            var packagePath = Path.GetFullPath(request.PackagePath);
            var opened = await reader.OpenAsync(packagePath, cancellationToken).ConfigureAwait(false);
            if (opened.Package is not { } package)
            {
                logger.LogWarning("Refused a package for import: {Problem}", opened.Refusal);
                return new(ImportPackageOutcome.PackageRefused, Refusal: opened.Refusal);
            }

            await package.DisposeAsync().ConfigureAwait(false);
            var id = imports.Register(packagePath);
            var jobId = await scheduler.EnqueueJobAsync(
                new JobRequest(
                    PackageImportJobs.Job,
                    "Import metadata",
                    JobPriority.UserAction,
                    [new WorkItemRequest(PackageImportJobs.Stage, Payload: id.ToString())]),
                cancellationToken).ConfigureAwait(false);
            logger.LogInformation(
                "Queued the import of package {PackageId} into {Library}",
                package.Manifest.PackageId,
                library.Library.Name);
            return new(ImportPackageOutcome.Started, jobId);
        }
        finally
        {
            if (!resolving)
            {
                ResolveImport.PackageResolveLock.Gate.Release();
            }

            Gate.Release();
        }
    }
}
