using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;

namespace MediaFileClassifier.UseCases.Tags.Operations;

/// <summary>
/// What the commands that ask for a tag operation share: they refuse during an import, store the request and start the
/// queue.
/// </summary>
/// <param name="queue">The queue.</param>
/// <param name="jobs">The job system.</param>
public sealed class TagOperationRequests(TagOperationQueue queue, IJobSystem? jobs = null)
{
    /// <summary>
    /// Stores a request and starts the queue.
    /// </summary>
    /// <param name="store">Stores the request; returns the operation, or <see langword="null"/> if it can't be done.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome.</returns>
    internal async Task<TagOperationResult> AskAsync(Func<IOpenLibrary, Task<Id<MetadataOperation>?>> store, CancellationToken cancellationToken)
    {
        if (jobs?.Current is not { } scheduler)
        {
            return new TagOperationResult(TagOperationOutcome.Unavailable);
        }

        var library = scheduler.Library;

        // An import that is queued right after this waits for the operation instead (TagOperationQueue.HoldAsync).
        if (PackageResolveLock.Gate.CurrentCount == 0
            || (await library.Jobs.GetUnfinishedJobsAsync(cancellationToken).ConfigureAwait(false)).Any(job => job.Type == PackageImportJobs.Job))
        {
            return new TagOperationResult(TagOperationOutcome.ImportRunning);
        }

        if (await store(library).ConfigureAwait(false) is not { } id)
        {
            return new TagOperationResult(TagOperationOutcome.Unavailable);
        }

        queue.RaiseChanged();
        await queue.DispatchAsync(scheduler, cancellationToken).ConfigureAwait(false);
        return new TagOperationResult(TagOperationOutcome.Queued, id);
    }
}
