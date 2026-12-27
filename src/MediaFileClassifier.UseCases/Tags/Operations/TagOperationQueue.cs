using System.Diagnostics.CodeAnalysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Tags.Operations;

/// <summary>
/// Runs the library-wide tag operations one after another (D1181), and tells the UI how far the running one is. The stored
/// operations are the queue: each gets its job when its turn comes, so a waiting one takes no slot of a resource pool.
/// </summary>
[SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The stage that started the running operation disposes it.")]
public sealed partial class TagOperationQueue : IDisposable
{
    private readonly SemaphoreSlim dispatching = new(1, 1);
    private readonly SemaphoreSlim library = new(1, 1);
    private readonly Lock gate = new();
    private readonly TimeProvider clock;
    private readonly ILogger<TagOperationQueue> logger;
    private IJobScheduler? lastScheduler;
    private RunningOperation? running;
    private TagOperationProgress? progress;

    /// <summary>
    /// Initializes a new instance of the <see cref="TagOperationQueue"/> class.
    /// </summary>
    /// <param name="clock">The clock.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="jobs">Tells when a job was cancelled in the processing panel, which stops its operation.</param>
    public TagOperationQueue(TimeProvider clock, ILogger<TagOperationQueue> logger, IJobProgress? jobs = null)
    {
        this.clock = clock;
        this.logger = logger;
        if (jobs is not null)
        {
            jobs.JobCancelled += OnJobCancelled;
        }
    }

    /// <summary>
    /// Raised when an operation was added, started, got on, or ended, on any thread. <see cref="Progress"/> tells how far
    /// the running one is; read the stored operations for the rest.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets how far the running operation is; <see langword="null"/> while none runs.
    /// </summary>
    public TagOperationProgress? Progress => Volatile.Read(ref progress);

    /// <summary>
    /// Queues the job of the next waiting operation, unless one is running. An operation whose job was cancelled counts as
    /// stopped.
    /// </summary>
    /// <param name="scheduler">The scheduler of the library.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the job is queued.</returns>
    public async Task DispatchAsync(IJobScheduler scheduler, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scheduler);

        lastScheduler = scheduler;
        var open = scheduler.Library;
        await dispatching.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Read before the jobs: a job that ends in between has ended its operation first.
            var active = await open.TagOperations.GetActiveAsync(cancellationToken).ConfigureAwait(false);
            if (active.Count == 0)
            {
                return;
            }

            var unfinished = (await open.Jobs.GetUnfinishedJobsAsync(cancellationToken).ConfigureAwait(false))
                .Where(job => job.Type == TagOperationJobs.Job).Select(job => job.Id).ToHashSet();
            foreach (var operation in active)
            {
                if (operation.JobId is { } jobId)
                {
                    if (unfinished.Contains(jobId))
                    {
                        return;
                    }

                    await StopLostAsync(open, operation, jobId, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var queued = await scheduler.EnqueueJobAsync(
                    new JobRequest(TagOperationJobs.Job, Describe(operation), JobPriority.UserAction, [new WorkItemRequest(TagOperationJobs.Stage, Payload: operation.OperationId.ToString())]),
                    cancellationToken).ConfigureAwait(false);

                // The job may have started or even ended already; then it wrote its ID itself.
                await open.TagOperations.UpdateAsync(
                    operation.OperationId,
                    (stored, rules) => stored is { Waiting: not null, JobId: null } ? (stored with { JobId = queued }, rules) : null,
                    cancellationToken).ConfigureAwait(false);
                return;
            }
        }
        finally
        {
            dispatching.Release();
        }
    }

    /// <summary>
    /// Stops an operation or its undo (D1181): what is done stays, and its rules are removed. One that waits doesn't start.
    /// </summary>
    /// <param name="open">The library.</param>
    /// <param name="id">The operation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether there was something to stop. A running one ends shortly after.</returns>
    public async Task<bool> StopAsync(IOpenLibrary open, Id<MetadataOperation> id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(open);

        if (await open.TagOperations.FindAsync(id, cancellationToken).ConfigureAwait(false) is not { IsActive: true } operation)
        {
            return false;
        }

        if (operation.Waiting is not null)
        {
            // It may start right now; then it isn't new any more and is stopped below.
            if (operation.State == TagOperationState.New
                ? await open.TagOperations.RemoveNewAsync(id, cancellationToken).ConfigureAwait(false)
                : await open.TagOperations.UpdateAsync(
                    id, (stored, rules) => stored.Waiting is null ? null : (stored with { Waiting = null }, rules), cancellationToken).ConfigureAwait(false) is not null)
            {
                RaiseChanged();
                return true;
            }
        }

        if (!RequestStop(id))
        {
            // Its job is paused, or about to start: with the operation ended, the job finds nothing to do.
            await EndWithoutJobAsync(open, operation, cancellationToken).ConfigureAwait(false);
            if (!RequestStop(id) && lastScheduler is { } scheduler && ReferenceEquals(scheduler.Library, open))
            {
                // A paused job doesn't start the next operation.
                await DispatchSafelyAsync(scheduler).ConfigureAwait(false);
            }
        }

        return true;
    }

    /// <summary>
    /// Keeps tag operations from running until the result is disposed, e.g. while a metadata import backs up and changes the
    /// library. Waits for the running one to end.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Dispose it to let them run again.</returns>
    public async Task<IDisposable> HoldAsync(CancellationToken cancellationToken)
    {
        await library.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Hold(library);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        dispatching.Dispose();
        library.Dispose();
    }

    /// <summary>
    /// Tells listeners that a stored operation changed.
    /// </summary>
    internal void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A listener's error must not end the operation.
            LogListenerFailed(exception);
        }
    }

    /// <summary>
    /// Registers the operation a job starts to work on, so it can be stopped.
    /// </summary>
    /// <param name="scheduler">The scheduler that runs the job.</param>
    /// <param name="id">The operation.</param>
    /// <param name="cancellationToken">The job's token.</param>
    /// <returns>The run. Dispose it when the work ended.</returns>
    internal RunningOperation Start(IJobScheduler scheduler, Id<MetadataOperation> id, CancellationToken cancellationToken)
    {
        // After a restart the job goes on by itself, and nothing was dispatched yet.
        lastScheduler = scheduler;
        var run = new RunningOperation(this, id, cancellationToken);
        lock (gate)
        {
            running = run;
        }

        return run;
    }

    /// <summary>
    /// Ends an operation in the library.
    /// </summary>
    /// <param name="open">The library.</param>
    /// <param name="id">The operation.</param>
    /// <param name="isComplete">Whether every item is done.</param>
    /// <param name="hasFailed">Whether an error ended it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="count">Writes the counts into the ended operation.</param>
    /// <returns>The ended operation, or <see langword="null"/> if it had ended already.</returns>
    internal async Task<TagOperation?> EndAsync(
        IOpenLibrary open,
        Id<MetadataOperation> id,
        bool isComplete,
        bool hasFailed,
        CancellationToken cancellationToken,
        Func<TagOperation, TagOperation>? count = null)
    {
        var ended = await open.TagOperations.UpdateAsync(
            id,
            (stored, rules) => stored.End(rules, isComplete, hasFailed, clock.GetUtcNow()) is { } end ? (count?.Invoke(end.Operation) ?? end.Operation, end.Rules) : null,
            cancellationToken).ConfigureAwait(false);
        if (ended is not null)
        {
            RaiseChanged();
        }

        return ended;
    }

    // Its job can't store how far it came, but the items that still show the tag tell it.
    private async Task EndWithoutJobAsync(IOpenLibrary open, TagOperation operation, CancellationToken cancellationToken)
    {
        var left = operation.State == TagOperationState.Running
            ? (await open.TagOperations.GetItemsAsync(operation, cancellationToken).ConfigureAwait(false)).Count(item => item.IsShown)
            : operation.TotalItems;
        await EndAsync(
            open,
            operation.OperationId,
            isComplete: false,
            hasFailed: false,
            cancellationToken,
            stored => stored with { ChangedItems = Math.Max(stored.ChangedItems, stored.TotalItems - left) }).ConfigureAwait(false);
    }

    // The job of an operation is gone, because the user cancelled it in the processing panel.
    private async Task StopLostAsync(IOpenLibrary open, TagOperation operation, Id<ProcessingJob> jobId, CancellationToken cancellationToken)
    {
        if (operation.Waiting is null)
        {
            await EndWithoutJobAsync(open, operation, cancellationToken).ConfigureAwait(false);
        }
        else if (operation.State == TagOperationState.New)
        {
            await open.TagOperations.RemoveNewAsync(operation.OperationId, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await open.TagOperations.UpdateAsync(
                operation.OperationId, (stored, rules) => stored.JobId == jobId ? (stored with { Waiting = null }, rules) : null, cancellationToken).ConfigureAwait(false);
        }

        RaiseChanged();
    }

    private bool RequestStop(Id<MetadataOperation> id)
    {
        lock (gate)
        {
            return running?.Id == id && running.RequestStop();
        }
    }

    private void Report(TagOperationProgress? current)
    {
        Volatile.Write(ref progress, current);
        RaiseChanged();
    }

    private void OnJobCancelled(object? sender, JobFinishedEventArgs cancelled)
    {
        // Raised for a closing library too; its job is still unfinished then, so nothing changes.
        if (cancelled.Progress.Type == TagOperationJobs.Job
            && lastScheduler is { } scheduler && (cancelled.Library is null || ReferenceEquals(cancelled.Library, scheduler.Library)))
        {
            _ = DispatchSafelyAsync(scheduler);
        }
    }

    private async Task DispatchSafelyAsync(IJobScheduler scheduler)
    {
        try
        {
            await DispatchAsync(scheduler).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Opening the Changes tab or starting another operation tries again.
            LogDispatchFailed(exception);
        }
    }

    // What the job list shows; the page has its own texts.
    private static string Describe(TagOperation operation) =>
        string.Join(", ", operation.Sources.Select(source => source.Value)) + (operation.Target is { } target ? $" → {target}" : string.Empty);

    [LoggerMessage(Level = LogLevel.Error, Message = "A listener to tag operations failed")]
    private partial void LogListenerFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not start the next tag operation")]
    private partial void LogDispatchFailed(Exception exception);

    /// <summary>
    /// The operation a job works on.
    /// </summary>
    internal sealed class RunningOperation : IDisposable
    {
        private readonly TagOperationQueue queue;
        private readonly CancellationTokenSource stop;

        /// <summary>
        /// Initializes a new instance of the <see cref="RunningOperation"/> class.
        /// </summary>
        /// <param name="queue">The queue.</param>
        /// <param name="id">The operation.</param>
        /// <param name="cancellationToken">The job's token.</param>
        public RunningOperation(TagOperationQueue queue, Id<MetadataOperation> id, CancellationToken cancellationToken)
        {
            this.queue = queue;
            Id = id;
            stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        /// <summary>Gets the operation.</summary>
        public Id<MetadataOperation> Id { get; }

        /// <summary>Gets a token that is cancelled when the user stops the operation, or with the job.</summary>
        public CancellationToken Token => stop.Token;

        /// <summary>Gets a value indicating whether the user stopped it.</summary>
        public bool IsStopRequested { get; private set; }

        /// <summary>
        /// Tells the UI how far it is.
        /// </summary>
        /// <param name="isUndo">Whether it's being undone.</param>
        /// <param name="done">Items done.</param>
        /// <param name="total">All items.</param>
        public void Report(bool isUndo, int done, int total) => queue.Report(new TagOperationProgress(Id, isUndo, Math.Min(done, total), total));

        /// <summary>
        /// Stops it.
        /// </summary>
        /// <returns><see langword="true"/>.</returns>
        public bool RequestStop()
        {
            IsStopRequested = true;
            _ = stop.CancelAsync();
            return true;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            lock (queue.gate)
            {
                if (ReferenceEquals(queue.running, this))
                {
                    queue.running = null;
                }
            }

            queue.Report(null);
            stop.Dispose();
        }
    }

    private sealed class Hold(SemaphoreSlim held) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                held.Release();
            }
        }
    }
}
