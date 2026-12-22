using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.Infrastructure.Abstractions.Jobs;

/// <summary>
/// What a stage handler gets for a work item.
/// </summary>
/// <param name="WorkItem">The work item, running.</param>
/// <param name="Scheduler">The scheduler of the library, e.g. to enqueue the next stage with <see cref="IJobScheduler.EnqueueWorkAsync"/>.</param>
public sealed record WorkItemContext(WorkItem WorkItem, IJobScheduler Scheduler)
{
    /// <summary>
    /// Gets the library the work is for. It stays open until the handler returns.
    /// </summary>
    public IOpenLibrary Library => Scheduler.Library;

    /// <summary>
    /// Gets how the scheduler is asked for <see cref="BeginFinalStep"/>: <see langword="false"/> if the job is being cancelled.
    /// </summary>
    public Func<bool>? TryBeginFinalStep { get; init; }

    /// <summary>
    /// Tells the scheduler, right before a change that can't be taken back, that the work will finish: from then on
    /// <see cref="IJobScheduler.CancelJobAsync"/> refuses the job, so a job shown as cancelled never made the change. The
    /// handler must not stop on its token afterwards.
    /// </summary>
    /// <param name="cancellationToken">The handler's token.</param>
    /// <exception cref="OperationCanceledException">The work was cancelled or stopped first; the change must not be made.</exception>
    public void BeginFinalStep(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (TryBeginFinalStep?.Invoke() == false)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }
}
