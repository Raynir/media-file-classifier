using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;

/// <summary>
/// Exports the open library's metadata to a library package as a background job (E07-S08-T01, D074): one work item
/// that writes the whole package, at user-action priority. Its progress is in <see cref="PackageExports"/>.
/// </summary>
/// <param name="Options">What to export.</param>
/// <param name="DestinationPath">The file to create or replace; its folder must exist.</param>
/// <param name="Format">The package, or a flat CSV or JSON file with one row per item (D927).</param>
public sealed record ExportPackageCommand(LibraryPackageOptions Options, string DestinationPath, ExportFormat Format = ExportFormat.Package) : IRequest<ExportPackageResult>;

/// <summary>
/// What <see cref="ExportPackageCommand"/> did.
/// </summary>
/// <param name="Outcome">Whether the export started, and why not.</param>
/// <param name="JobId">The export's job, when it started.</param>
public sealed record ExportPackageResult(ExportPackageOutcome Outcome, Id<ProcessingJob>? JobId = null);

/// <summary>
/// Whether an export started.
/// </summary>
public enum ExportPackageOutcome
{
    /// <summary>
    /// The export job is queued.
    /// </summary>
    Started,

    /// <summary>
    /// Another export of the library is unfinished (user's choice, 2026-12-20: refuse, don't queue).
    /// </summary>
    Busy,

    /// <summary>
    /// The destination's folder doesn't exist.
    /// </summary>
    DestinationFolderMissing,

    /// <summary>
    /// A folders export without folders, or a selection export without items.
    /// </summary>
    NothingChosen,

    /// <summary>
    /// No library is open, or processing isn't available.
    /// </summary>
    Unavailable,
}

/// <summary>
/// Job and stage keys of the package export.
/// </summary>
public static class PackageExportJobs
{
    /// <summary>
    /// The job type.
    /// </summary>
    public const string Job = "package.export";

    /// <summary>
    /// The stage that writes the package; its payload is the request's ID in <see cref="PackageExports"/>.
    /// </summary>
    public const string Stage = "package.export.write";
}

/// <summary>
/// Handles <see cref="ExportPackageCommand"/>.
/// </summary>
/// <param name="exports">Keeps the request for the job.</param>
/// <param name="logger">Logger.</param>
/// <param name="jobs">The job system, or <c>null</c> where there's none.</param>
public sealed class ExportPackageCommandHandler(
    PackageExports exports,
    ILogger<ExportPackageCommandHandler> logger,
    IJobSystem? jobs = null) : IRequestHandler<ExportPackageCommand, ExportPackageResult>
{
    /// <summary>
    /// Makes the busy check and the enqueue one step, so two quick clicks don't queue two exports.
    /// </summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <inheritdoc />
    public async Task<ExportPackageResult> Handle(ExportPackageCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Options);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DestinationPath);

        if (jobs?.Current is not { } scheduler)
        {
            return new(ExportPackageOutcome.Unavailable);
        }

        var options = request.Options;
        if ((options.Scope == PackageScope.Folders && options.FolderIds is not { Count: > 0 })
            || (options.Scope == PackageScope.Selection && options.ItemIds is not { Count: > 0 }))
        {
            return new(ExportPackageOutcome.NothingChosen);
        }

        var destination = Path.GetFullPath(request.DestinationPath);
        if (!Directory.Exists(Path.GetDirectoryName(destination)))
        {
            return new(ExportPackageOutcome.DestinationFolderMissing);
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var unfinished = await scheduler.Library.Jobs.GetUnfinishedJobsAsync(cancellationToken).ConfigureAwait(false);
            if (unfinished.Any(job => job.Type == PackageExportJobs.Job))
            {
                return new(ExportPackageOutcome.Busy);
            }

            var id = exports.Register(new PackageExportRequest(options, destination, request.Format));
            var jobId = await scheduler.EnqueueJobAsync(
                new JobRequest(
                    PackageExportJobs.Job,
                    "Export metadata",
                    JobPriority.UserAction,
                    [new WorkItemRequest(PackageExportJobs.Stage, Payload: id.ToString())]),
                cancellationToken).ConfigureAwait(false);
            logger.LogInformation(
                "Queued a package export of {Library} (scope {Scope}, embeddings {Embeddings})",
                scheduler.Library.Library.Name,
                options.Scope,
                options.Embeddings);
            return new(ExportPackageOutcome.Started, jobId);
        }
        finally
        {
            Gate.Release();
        }
    }
}
