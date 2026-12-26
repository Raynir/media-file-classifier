using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.UseCases.Tests.Analysis;

/// <summary>
/// Background processing that runs <see cref="Current"/>, or isn't running when it's <see langword="null"/>.
/// </summary>
internal sealed class FakeJobSystem(IJobScheduler? scheduler) : IJobSystem
{
    public IJobScheduler? Current => scheduler;

    public Task<IJobScheduler> StartAsync(IOpenLibrary library, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task StopAsync() => Task.CompletedTask;

    public Task<int> CountPendingAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
}

/// <summary>
/// A scheduler that records the jobs it's asked to queue.
/// </summary>
internal sealed class RecordingScheduler : IJobScheduler
{
    public List<JobRequest> Requests { get; } = [];

    public IOpenLibrary Library => OpenLibrary ?? throw new NotSupportedException();

    /// <summary>
    /// Gets the library <see cref="Library"/> returns; without one it throws.
    /// </summary>
    public IOpenLibrary? OpenLibrary { get; init; }

    public bool IsPaused { get; set; }

    public Task<Id<ProcessingJob>> EnqueueJobAsync(JobRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        return Task.FromResult(Id<ProcessingJob>.New());
    }

    public Task<bool> EnqueueWorkAsync(Id<ProcessingJob> jobId, IReadOnlyList<WorkItemRequest> workItems, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<bool> AppendWorkAsync(Id<ProcessingJob> jobId, IReadOnlyList<WorkItemRequest> workItems, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public List<Id<ProcessingJob>> Cancelled { get; } = [];

    // Cancelling fails unless a test says it works.
    public bool CancelWorks { get; init; }

    public Task<bool> CancelJobAsync(Id<ProcessingJob> jobId, CancellationToken cancellationToken = default)
    {
        if (!CancelWorks)
        {
            throw new NotSupportedException();
        }

        Cancelled.Add(jobId);
        return Task.FromResult(true);
    }

    public void Boost(IReadOnlyCollection<Id<MediaItem>> itemIds)
    {
    }

    public int GetPoolLimit(ResourcePool pool) => 1;

    public void SetPoolLimit(ResourcePool pool, int limit)
    {
    }

    public void Resume()
    {
    }

    public event EventHandler? PauseChanged
    {
        add { }
        remove { }
    }

    public void Pause()
    {
    }

    public bool IsPoolPaused(ResourcePool pool) => false;

    public void PausePool(ResourcePool pool)
    {
    }

    public void ResumePool(ResourcePool pool)
    {
    }

    public IDisposable HoldPool(ResourcePool pool)
    {
        Holds.Add(pool);
        return new Hold(() => Holds.Remove(pool));
    }

    public bool IsPoolHeld(ResourcePool pool) => Holds.Contains(pool);

    public Task<bool> RunNowAsync(Id<ProcessingJob> jobId, CancellationToken cancellationToken = default) => Task.FromResult(false);

    public bool IsRunNow(Id<ProcessingJob> jobId) => false;

    /// <summary>
    /// Gets the holds that aren't released, one entry each.
    /// </summary>
    public List<ResourcePool> Holds { get; } = [];

    private sealed class Hold(Action release) : IDisposable
    {
        public void Dispose() => release();
    }

    public Task<bool> PauseJobAsync(Id<ProcessingJob> jobId, CancellationToken cancellationToken = default) => Task.FromResult(PausedJobs.Add(jobId));

    public Task<bool> ResumeJobAsync(Id<ProcessingJob> jobId, CancellationToken cancellationToken = default) => Task.FromResult(PausedJobs.Remove(jobId));

    /// <summary>
    /// Gets the jobs paused through <see cref="PauseJobAsync"/>.
    /// </summary>
    public HashSet<Id<ProcessingJob>> PausedJobs { get; } = [];

    /// <summary>
    /// Gets how often the parked work was released.
    /// </summary>
    public int ReleaseCount { get; private set; }

    public void ReleaseParked() => ReleaseCount++;
}
