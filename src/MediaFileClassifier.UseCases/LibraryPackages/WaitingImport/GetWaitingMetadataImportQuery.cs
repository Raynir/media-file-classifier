using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediatR;

namespace MediaFileClassifier.UseCases.LibraryPackages.WaitingImport;

/// <summary>
/// Gets the metadata import of the open library that waits because processing is paused (MFC-1204, D1010), or
/// <see langword="null"/>. An import left over from an earlier run of the app isn't one: its package path is gone, so
/// resuming can't run it.
/// </summary>
public sealed record GetWaitingMetadataImportQuery : IRequest<WaitingMetadataImport?>;

/// <summary>
/// An unfinished metadata import that waits for Resume.
/// </summary>
/// <param name="JobId">The import job.</param>
/// <param name="PackagePath">The package it imports.</param>
/// <param name="IsJobPaused">Whether the import itself is paused, so <see cref="IJobScheduler.ResumeJobAsync"/> resumes it too.</param>
public sealed record WaitingMetadataImport(Id<ProcessingJob> JobId, string PackagePath, bool IsJobPaused);

/// <summary>
/// An unfinished metadata import of this app run.
/// </summary>
/// <param name="Job">The job.</param>
/// <param name="PackagePath">The package it imports.</param>
public sealed record UnfinishedMetadataImport(ProcessingJob Job, string PackagePath)
{
    /// <summary>
    /// Finds the unfinished import of a library that can still run.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="imports">The imports of this app run.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The import, or <see langword="null"/>. There is at most one per library.</returns>
    public static async Task<UnfinishedMetadataImport?> FindAsync(IOpenLibrary library, PackageImports imports, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(imports);

        foreach (var job in await library.Jobs.GetUnfinishedJobsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (job.Type != PackageImportJobs.Job)
            {
                continue;
            }

            foreach (var item in await library.Jobs.GetWorkItemsAsync(job.Id, cancellationToken).ConfigureAwait(false))
            {
                if (Guid.TryParse(item.Payload, out var id) && imports.Find(id) is { } path)
                {
                    return new UnfinishedMetadataImport(job, path);
                }
            }
        }

        return null;
    }
}

/// <summary>
/// Handles <see cref="GetWaitingMetadataImportQuery"/>.
/// </summary>
/// <param name="imports">The imports of this app run.</param>
/// <param name="jobs">The job system, or <see langword="null"/> where nothing is processed in the background.</param>
public sealed class GetWaitingMetadataImportQueryHandler(PackageImports imports, IJobSystem? jobs = null)
    : IRequestHandler<GetWaitingMetadataImportQuery, WaitingMetadataImport?>
{
    /// <inheritdoc />
    public async Task<WaitingMetadataImport?> Handle(GetWaitingMetadataImportQuery request, CancellationToken cancellationToken)
    {
        if (jobs?.Current is not { } scheduler
            || await UnfinishedMetadataImport.FindAsync(scheduler.Library, imports, cancellationToken).ConfigureAwait(false) is not { } import)
        {
            return null;
        }

        var isJobPaused = import.Job.State == ProcessingJobState.Paused;
        return isJobPaused || scheduler.IsPaused || scheduler.IsPoolPaused(ResourcePool.Io)
            ? new WaitingMetadataImport(import.Job.Id, import.PackagePath, isJobPaused)
            : null;
    }
}
