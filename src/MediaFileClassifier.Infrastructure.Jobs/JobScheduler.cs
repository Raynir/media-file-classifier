using System.Threading.Channels;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Errors;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Jobs.Errors;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.Jobs;

/// <summary>
/// Runs the jobs of one open library (E05-S01-T02). One dispatcher loop, on the thread pool, keeps a small buffer of
/// queued work items per resource pool, read from the database in run order, and starts the best one whenever a pool
/// is under its limit. The database stays the source of truth: the buffer is only a read-ahead.
/// </summary>
/// <remarks>
/// Work of a stage whose model isn't installed isn't dispatched, and jobs left with only such work wait in
/// <see cref="ProcessingJobState.WaitingForModel"/> (D037). When a model is installed, they're queued again.
/// Work that failed because an AI provider is unavailable is parked until the provider's circuit closes (E05-S04-T03).
/// Work for an item whose folder is Offline is parked until the folder is Online again (D188, D025).
/// Processing can be paused as a whole, per pool and per job (E05-S05): paused work isn't started, and running work
/// gets <see cref="StopGracePeriod"/> to finish before it's cancelled and put back in the queue.
/// </remarks>
internal sealed partial class JobScheduler : IJobScheduler, IAsyncDisposable
{
    /// <summary>
    /// Number of queued work items read ahead per pool.
    /// </summary>
    private const int PageSize = 64;

    /// <summary>
    /// How long running work may take to finish when the library closes, before it's cancelled.
    /// </summary>
    public static readonly TimeSpan StopGracePeriod = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long the dispatcher waits after an error before it reads the queue again.
    /// </summary>
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private readonly IReadOnlyDictionary<string, IStageHandler> handlers;
    private readonly IReadOnlyDictionary<string, ModelPurpose> modelStages;
    private readonly IModelAvailability? models;
    private readonly JobProgressTracker progress;
    private readonly TimeProvider clock;
    private readonly ILogger logger;
    private readonly IErrorClassifier classifier;
    private readonly RetryPolicy retryPolicy;
    private readonly JobRetention retention;
    private readonly IProviderCircuitBreaker? breaker;
    private readonly Lock gate = new();
    private readonly Dictionary<ResourcePool, PoolState> pools;
    private readonly Dictionary<Id<WorkItem>, RunningWork> running = [];
    private readonly HashSet<Id<ProcessingJob>> cancelledJobs = [];
    private readonly HashSet<ResourcePool> pausedPools = [];

    // The stages the processing levels never slow down, and the pools they run in.
    private readonly HashSet<string> exemptStages;
    private readonly HashSet<ResourcePool> exemptStagePools;

    // The jobs the user chose to run now, whatever the level.
    private readonly HashSet<Id<ProcessingJob>> runNowJobs = [];

    // How many operations hold each pool (HoldPool), apart from the user's pauses.
    private readonly Dictionary<ResourcePool, int> poolHolds = [];

    // Jobs paused while this scheduler runs, so their running work is settled; the stored job state is the truth.
    private readonly HashSet<Id<ProcessingJob>> pausedJobs = [];

    // Jobs whose cancel or pause is being stored: none of their work starts, and stopped work isn't recorded meanwhile.
    private readonly Dictionary<Id<ProcessingJob>, JobStop> stoppingJobs = [];
    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly CancellationTokenSource stopping = new();
    private readonly CancellationTokenSource aborting = new();

    // The providers each stage was seen failing with: a completed work item of the stage means they answered.
    private readonly Dictionary<string, HashSet<string>> stageProviders = new(StringComparer.Ordinal);
    private HashSet<Id<MediaItem>> boosted = [];
    private bool boostChanged;
    private HashSet<string> waitingStages = new(StringComparer.Ordinal);
    private bool modelsChanged = true;
    private int releaseRequests;
    private ProcessingLevel level;

    // Whether the level holds only AI work (ProcessingLimitState.FilesAtFullSpeed).
    private bool filesAtFullSpeed;

    // The rest of the AI pool after an item (ProcessingLevel.SlowDown).
    private Rest? rest;
    private DateTimeOffset? nextRetryAt;
    private bool retriesChanged = true;

    // Parked work is released when a circuit closes, and when the library opens, because circuits live in memory.
    private bool releaseParked;
    private HashSet<string> openCircuits = new(StringComparer.Ordinal);

    // Retries due by this time were visible to the queue reads since the last OnRetriesDue; later ones need a wake-up.
    private DateTimeOffset retryHorizon = DateTimeOffset.MinValue;
    private Task loop = Task.CompletedTask;
    private volatile bool paused;

    // Whether the global pause is the user's (or restored from the user's last session), not the "ask first" wait on open.
    private bool pausedByUser;

    // Counts the pauses of each scope (all processing, a pool, a job), so a settle cancels work only for the pause that
    // started it: after Resume and another pause, the newer pause's own settle gives the work its full grace period.
    private readonly Dictionary<object, int> pauseGenerations = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="JobScheduler"/> class. Call <see cref="Start"/> to start it.
    /// </summary>
    /// <param name="library">The open library.</param>
    /// <param name="handlers">The registered stage handlers.</param>
    /// <param name="limits">Concurrency limit of each pool.</param>
    /// <param name="progress">The progress counters, kept up to date as work is added and finishes.</param>
    /// <param name="clock">Clock.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="models">
    /// Which models are installed, or <see langword="null"/> to dispatch every stage regardless.
    /// </param>
    /// <param name="classifier">Classifies failures, or <see langword="null"/> for the .NET exception rules only.</param>
    /// <param name="retryPolicy">When transient failures are retried, or <see langword="null"/> for <see cref="RetryPolicy.Default"/>.</param>
    /// <param name="breaker">Pauses unavailable AI providers, or <see langword="null"/> to retry their failures like any other.</param>
    /// <param name="retention">How long finished jobs are kept, or <see langword="null"/> for <see cref="JobRetention.Default"/>.</param>
    /// <param name="level">The processing level to start with.</param>
    /// <param name="filesAtFullSpeed">Whether that level leaves file and thumbnail work at full speed.</param>
    public JobScheduler(
        IOpenLibrary library,
        IEnumerable<IStageHandler> handlers,
        IReadOnlyDictionary<ResourcePool, int> limits,
        JobProgressTracker progress,
        TimeProvider clock,
        ILogger logger,
        IModelAvailability? models = null,
        IErrorClassifier? classifier = null,
        RetryPolicy? retryPolicy = null,
        IProviderCircuitBreaker? breaker = null,
        JobRetention? retention = null,
        ProcessingLevel level = ProcessingLevel.FullSpeed,
        bool filesAtFullSpeed = false)
    {
        Library = library;
        this.level = level;
        this.filesAtFullSpeed = filesAtFullSpeed;
        this.retention = retention ?? JobRetention.Default;
        this.breaker = breaker;

        // Work parked in an earlier session runs again: its provider or folder may be back.
        releaseParked = true;
        if (breaker is not null)
        {
            openCircuits = [.. breaker.OpenCircuits.Select(circuit => circuit.ProviderId)];
            breaker.Changed += OnCircuitsChanged;
        }

        this.classifier = classifier ?? new ErrorClassifier([]);
        this.retryPolicy = retryPolicy ?? RetryPolicy.Default;
        this.handlers = handlers.ToDictionary(handler => handler.Stage, StringComparer.Ordinal);
        var exempt = this.handlers.Values.OfType<ILimitExemptStage>().ToList();
        exemptStages = exempt.Select(stage => stage.Stage).ToHashSet(StringComparer.Ordinal);
        exemptStagePools = [.. exempt.Select(stage => stage.Pool)];
        this.models = models;
        modelStages = models is null
            ? new Dictionary<string, ModelPurpose>()
            : this.handlers.Values.OfType<IModelDependentStage>().ToDictionary(stage => stage.Stage, stage => stage.RequiredModel, StringComparer.Ordinal);
        if (models is not null)
        {
            models.Changed += OnModelsChanged;
        }

        this.progress = progress;
        this.clock = clock;
        this.logger = logger;
        pools = Enum.GetValues<ResourcePool>().ToDictionary(pool => pool, pool => new PoolState(Math.Max(0, limits.GetValueOrDefault(pool, 1))));
    }

    /// <summary>
    /// The pause scope of all processing, for <see cref="Settle"/>.
    /// </summary>
    private static readonly object AllScope = new();

    /// <summary>
    /// The pause scope of AI work held by <see cref="ProcessingLevel.PauseAi"/>, for <see cref="Settle"/>.
    /// </summary>
    private static readonly object LevelScope = new();

    /// <summary>
    /// Raised by the dispatcher, without holding a lock, each time it finds that nothing runs and nothing can start:
    /// what's left, if anything, is paused or waits for a model, a folder or a provider.
    /// </summary>
    internal event EventHandler? QueueEmpty;

    /// <inheritdoc />
    public event EventHandler? PauseChanged;

    /// <summary>
    /// Gets whether all processing is paused by the user, as opposed to the wait when a library opens and the settings
    /// say to ask first. Only the user's pause is kept for the next session (E05-S05-T03).
    /// </summary>
    public bool IsPausedByUser
    {
        get
        {
            lock (gate)
            {
                return paused && pausedByUser;
            }
        }
    }

    /// <inheritdoc />
    public IOpenLibrary Library { get; }

    /// <inheritdoc />
    public bool IsPaused => paused;

    /// <summary>
    /// Starts the dispatcher loop.
    /// </summary>
    /// <param name="startPaused">Whether to wait for <see cref="Resume"/> before starting any work.</param>
    /// <param name="pausedByUser">Whether that wait is the user's pause restored from the last session, rather than the settings asking first.</param>
    public void Start(bool startPaused, bool pausedByUser = false)
    {
        paused = startPaused;
        this.pausedByUser = startPaused && pausedByUser;
        loop = Task.Run(RunLoopAsync);
    }

    /// <inheritdoc />
    public async Task<Id<ProcessingJob>> EnqueueJobAsync(JobRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Type);

        var now = clock.GetUtcNow();
        var job = new ProcessingJob
        {
            Id = Id<ProcessingJob>.New(),
            Type = request.Type,
            Description = request.Description,
            FolderId = request.FolderId,
            ItemIds = request.ItemIds,
            Priority = (int)request.Priority,
            CreatedAt = now,
        };
        var workItems = CreateWorkItems(job.Id, job.Priority, request.WorkItems, now);

        // Counted first, so a work item can't finish before its job is tracked. A write that fails takes back only the
        // batches it didn't store: the stored ones run (MFC-1010).
        var addition = progress.AddWork(job, workItems);
        var stored = new StoredWorkItems();
        try
        {
            await Library.Jobs.AddJobAsync(job, workItems, stored.Add, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            progress.EndAddWork(addition, stored.NotStored(workItems));

            // Batches stored before a failure run too, so the loop wakes for them.
            if (stored.Any)
            {
                OnNewWork();
            }
        }

        return job.Id;
    }

    /// <inheritdoc />
    public Task<bool> EnqueueWorkAsync(Id<ProcessingJob> jobId, IReadOnlyList<WorkItemRequest> workItems, CancellationToken cancellationToken = default) =>
        AddWorkAsync(jobId, workItems, onlyWhileActive: false, cancellationToken);

    /// <inheritdoc />
    public Task<bool> AppendWorkAsync(Id<ProcessingJob> jobId, IReadOnlyList<WorkItemRequest> workItems, CancellationToken cancellationToken = default) =>
        AddWorkAsync(jobId, workItems, onlyWhileActive: true, cancellationToken);

    // The repository checks the job's state again in the write, so a job that finishes meanwhile isn't revived.
    private async Task<bool> AddWorkAsync(Id<ProcessingJob> jobId, IReadOnlyList<WorkItemRequest> workItems, bool onlyWhileActive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workItems);

        var job = await Library.Jobs.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null
            || (onlyWhileActive && job.State is not (ProcessingJobState.Queued or ProcessingJobState.Running or ProcessingJobState.WaitingForModel)))
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var created = CreateWorkItems(jobId, job.Priority, workItems, now);
        var addition = progress.AddWork(job, created);
        var stored = new StoredWorkItems();
        var added = false;
        try
        {
            added = await Library.Jobs.AddWorkItemsAsync(jobId, created, now, stored.Add, onlyWhileActive, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            progress.EndAddWork(addition, stored.NotStored(created));

            // Batches stored before a failure, or before the job was cancelled, run too, so the loop wakes for them.
            if (stored.Any)
            {
                OnNewWork();
            }
        }

        return added;
    }

    /// <inheritdoc />
    public async Task<bool> CancelJobAsync(Id<ProcessingJob> jobId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The running work is stopped before the state is stored: the write waits for the write ahead of it, which can be
        // the running work's own (a package merge), and stopping it only after that commits is too late (MFC-491).
        List<CancellationTokenSource> toCancel;
        bool marked;
        lock (gate)
        {
            if (running.Values.Any(work => work.JobId == jobId && work.IsFinal))
            {
                return false;
            }

            marked = cancelledJobs.Add(jobId);
            BeginStop(jobId);
            toCancel = [.. running.Values.Where(work => work.JobId == jobId).Select(work => work.Cancellation)];
        }

        var cancelled = false;
        var wasPaused = false;
        try
        {
            await CancelAllAsync(toCancel).ConfigureAwait(false);
            cancelled = await Library.Jobs.CancelJobAsync(jobId, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            if (cancelled)
            {
                progress.RemoveJob(jobId);
            }
        }
        finally
        {
            lock (gate)
            {
                if (cancelled)
                {
                    cancelledJobs.Add(jobId);
                    wasPaused = pausedJobs.Remove(jobId);
                    runNowJobs.Remove(jobId);
                    if (rest?.JobId == jobId)
                    {
                        rest = null;
                    }
                }
                else if (marked)
                {
                    // Work stopped for a cancel that wasn't stored goes back in the queue.
                    cancelledJobs.Remove(jobId);
                }
            }

            EndStop(jobId);
        }

        if (wasPaused)
        {
            OnPauseChanged();
        }

        return cancelled;
    }

    /// <inheritdoc />
    public void Boost(IReadOnlyCollection<Id<MediaItem>> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        lock (gate)
        {
            boosted = [.. itemIds];
            boostChanged = true;
        }

        Wake();
    }

    /// <inheritdoc />
    public int GetPoolLimit(ResourcePool pool)
    {
        lock (gate)
        {
            return EffectiveLimit(pool);
        }
    }

    /// <inheritdoc />
    public void SetPoolLimit(ResourcePool pool, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        lock (gate)
        {
            pools[pool].Limit = limit;
        }

        Wake();
    }

    /// <summary>
    /// Changes the processing level (E05-S06). Running file and thumbnail work finishes. When AI analysis is held, its
    /// running work is settled like a pause does, and any other change ends no work.
    /// </summary>
    /// <param name="value">The level.</param>
    /// <param name="keepFilesAtFullSpeed">Whether the level leaves file and thumbnail work at full speed.</param>
    internal void SetLevel(ProcessingLevel value, bool keepFilesAtFullSpeed = false)
    {
        bool holdsAi;
        lock (gate)
        {
            if (level == value && filesAtFullSpeed == keepFilesAtFullSpeed)
            {
                return;
            }

            holdsAi = value == ProcessingLevel.PauseAi && level != value;
            level = value;
            filesAtFullSpeed = keepFilesAtFullSpeed;
            if (value == ProcessingLevel.FullSpeed)
            {
                rest = null;
            }
        }

        if (holdsAi)
        {
            Settle(LevelScope, work => work.Pool == ResourcePool.Ai && !IsExempt(work.JobId, work.Stage));
        }

        Wake();
    }

    /// <summary>
    /// Handles the computer's wake-up. The clock counts the time asleep, which was neither work to rest from nor
    /// less than a rest.
    /// </summary>
    internal void OnResumed()
    {
        lock (gate)
        {
            rest = null;
            foreach (var work in running.Values)
            {
                work.StartedAt = work.StartedAt is null ? null : clock.GetTimestamp();
            }
        }

        Wake();
    }

    /// <inheritdoc />
    public async Task<bool> RunNowAsync(Id<ProcessingJob> jobId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Added before the job is read, so a job that ends meanwhile removes the entry itself.
        bool added;
        lock (gate)
        {
            added = runNowJobs.Add(jobId);
            foreach (var pool in pools.Values)
            {
                pool.ExemptExhausted = false;
            }
        }

        var remove = added;
        bool active;
        try
        {
            active = await Library.Jobs.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false) is { } job
                && !ProcessingJobStateTransitions.IsFinished(job.State);
            remove = !active;
        }
        finally
        {
            // A failed read doesn't end an earlier Run now of the job.
            if (remove)
            {
                lock (gate)
                {
                    runNowJobs.Remove(jobId);
                }
            }
        }

        if (active)
        {
            LogRunNow(jobId.ToString());
            OnPauseChanged();
            Wake();
        }

        return active;
    }

    /// <inheritdoc />
    public bool IsRunNow(Id<ProcessingJob> jobId)
    {
        lock (gate)
        {
            return runNowJobs.Contains(jobId);
        }
    }

    /// <inheritdoc />
    public void Pause()
    {
        bool wasPaused;
        lock (gate)
        {
            if (paused && pausedByUser)
            {
                return;
            }

            // Pausing while the library waits for "ask first" makes it the user's pause; nothing runs to settle.
            wasPaused = paused;
            paused = true;
            pausedByUser = true;
        }

        LogPaused("all");
        OnPauseChanged();
        if (!wasPaused)
        {
            Settle(AllScope, _ => true);
        }
    }

    /// <inheritdoc />
    public void Resume()
    {
        lock (gate)
        {
            if (!paused)
            {
                return;
            }

            paused = false;
            pausedByUser = false;
            MarkAllPoolsStale();
        }

        LogResumed("all");
        OnPauseChanged();
        Wake();
    }

    /// <inheritdoc />
    public bool IsPoolPaused(ResourcePool pool)
    {
        lock (gate)
        {
            return pausedPools.Contains(pool);
        }
    }

    /// <inheritdoc />
    public void PausePool(ResourcePool pool)
    {
        lock (gate)
        {
            if (!pausedPools.Add(pool))
            {
                return;
            }
        }

        LogPaused(pool.ToString());
        OnPauseChanged();
        Settle(pool, work => work.Pool == pool);
    }

    /// <inheritdoc />
    public void ResumePool(ResourcePool pool)
    {
        lock (gate)
        {
            if (!pausedPools.Remove(pool))
            {
                return;
            }

            pools[pool].Invalidate();
        }

        LogResumed(pool.ToString());
        OnPauseChanged();
        Wake();
    }

    /// <inheritdoc />
    public IDisposable HoldPool(ResourcePool pool)
    {
        lock (gate)
        {
            poolHolds[pool] = poolHolds.GetValueOrDefault(pool) + 1;
        }

        LogHeld(pool);
        OnPauseChanged();
        Settle(new HoldScope(pool), work => work.Pool == pool);
        return new PoolHold(this, pool);
    }

    /// <inheritdoc />
    public bool IsPoolHeld(ResourcePool pool)
    {
        lock (gate)
        {
            return poolHolds.ContainsKey(pool);
        }
    }

    private void ReleasePool(ResourcePool pool)
    {
        lock (gate)
        {
            if (poolHolds[pool] > 1)
            {
                poolHolds[pool]--;
                return;
            }

            poolHolds.Remove(pool);
            pools[pool].Invalidate();
        }

        LogReleased(pool);
        OnPauseChanged();
        Wake();
    }

    /// <inheritdoc />
    public async Task<bool> PauseJobAsync(Id<ProcessingJob> jobId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The grace period starts before the state is stored, because the write can wait for the running work's own write,
        // see CancelJobAsync. BeginStop keeps the job's queued work from starting, so what runs now is all there is to
        // settle; once stored, JobRepository.StartAsync refuses it.
        bool alreadyPaused;
        lock (gate)
        {
            alreadyPaused = pausedJobs.Contains(jobId);
            BeginStop(jobId);
        }

        try
        {
            if (!alreadyPaused)
            {
                Settle(jobId, work => work.JobId == jobId);
            }

            if (!await Library.Jobs.PauseJobAsync(jobId, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            lock (gate)
            {
                pausedJobs.Add(jobId);
            }

            if (alreadyPaused)
            {
                // The entry was left from a pause the job finished in: the work that runs since isn't settled yet.
                Settle(jobId, work => work.JobId == jobId);
            }
        }
        finally
        {
            EndStop(jobId);
        }

        LogPaused(jobId.ToString());
        OnPauseChanged();
        return true;
    }

    /// <inheritdoc />
    public async Task<bool> ResumeJobAsync(Id<ProcessingJob> jobId, CancellationToken cancellationToken = default)
    {
        var resumed = await Library.Jobs.ResumeJobAsync(jobId, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        lock (gate)
        {
            // Also when it wasn't paused any more, e.g. it finished while paused: the entry is stale then.
            pausedJobs.Remove(jobId);
            if (resumed)
            {
                MarkAllPoolsStale();
            }
        }

        if (!resumed)
        {
            return false;
        }

        LogResumed(jobId.ToString());
        OnPauseChanged();
        Wake();
        return true;
    }

    /// <inheritdoc />
    public void ReleaseParked()
    {
        lock (gate)
        {
            releaseParked = true;
            releaseRequests++;
        }

        Wake();
    }

    /// <summary>
    /// Stops the scheduler before the library closes (E05-S01-T06): no new work starts, running work gets
    /// <see cref="StopGracePeriod"/> to finish, and what's still running then is cancelled and put back in the queue.
    /// </summary>
    /// <returns>A task that completes when no work is running and nothing more will be written.</returns>
    public async Task StopAsync()
    {
        if (models is not null)
        {
            models.Changed -= OnModelsChanged;
        }

        if (breaker is not null)
        {
            breaker.Changed -= OnCircuitsChanged;
        }

        await stopping.CancelAsync().ConfigureAwait(false);
        await loop.ConfigureAwait(false);
        var all = Task.WhenAll(RunningTasks());
        if (await Task.WhenAny(all, Task.Delay(StopGracePeriod, clock)).ConfigureAwait(false) != all)
        {
            await aborting.CancelAsync().ConfigureAwait(false);
        }

        await all.ConfigureAwait(false);
    }

    /// <summary>
    /// Stops the scheduler, see <see cref="StopAsync"/>.
    /// </summary>
    /// <returns>A task that completes when no work is running.</returns>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        stopping.Dispose();
        aborting.Dispose();
    }

    /// <summary>
    /// Gets the number of work items running in a pool, for tests and diagnostics.
    /// </summary>
    /// <param name="pool">The pool.</param>
    /// <returns>The number of running work items.</returns>
    internal int GetRunningCount(ResourcePool pool)
    {
        lock (gate)
        {
            return pools[pool].Running;
        }
    }

    /// <summary>
    /// Gets whether a work item runs before another: user-initiated actions first, then boosted items, then by
    /// priority, then oldest first. Called under the lock.
    /// </summary>
    private bool RunsBefore(WorkItem candidate, WorkItem best)
    {
        var candidateRank = Rank(candidate);
        var bestRank = Rank(best);
        return candidateRank != bestRank
            ? candidateRank > bestRank
            : candidate.Priority != best.Priority
                ? candidate.Priority > best.Priority
                : candidate.CreatedAt != best.CreatedAt
                    ? candidate.CreatedAt < best.CreatedAt
                    : string.CompareOrdinal(candidate.Id.ToString(), best.Id.ToString()) < 0;
    }

    /// <summary>
    /// Gets whether work isn't limited by the processing level. Called under the lock.
    /// </summary>
    private bool IsExempt(Id<ProcessingJob> jobId, string stage) => runNowJobs.Contains(jobId) || exemptStages.Contains(stage);

    /// <summary>
    /// Gets whether the level leaves a pool alone. Called under the lock.
    /// </summary>
    private bool IsAtFullSpeed(ResourcePool resource) =>
        level == ProcessingLevel.FullSpeed || (filesAtFullSpeed && resource != ResourcePool.Ai);

    /// <summary>
    /// Gets a pool's limit at the current level: the user's limit, or a quarter of it when processing is slowed. Called
    /// under the lock.
    /// </summary>
    private int EffectiveLimit(ResourcePool resource)
    {
        var limit = pools[resource].Limit;
        return IsAtFullSpeed(resource) ? limit
            : resource != ResourcePool.Ai ? Math.Min(limit, Math.Max(1, limit / 4))
            : level == ProcessingLevel.PauseAi ? 0
            : Math.Min(limit, 1);
    }

    /// <summary>
    /// Gets whether the level lets a pool start work that isn't exempt. Called under the lock.
    /// </summary>
    private bool LevelAllowsStart(ResourcePool resource)
    {
        if (IsAtFullSpeed(resource))
        {
            return true;
        }

        if (resource == ResourcePool.Ai && RestLeft() > TimeSpan.Zero)
        {
            return false;
        }

        return running.Values.Count(work => work.Pool == resource && !IsExempt(work.JobId, work.Stage)) < EffectiveLimit(resource);
    }

    /// <summary>
    /// Gets how long the AI pool still rests, and forgets a rest that's over. Called under the lock.
    /// </summary>
    private TimeSpan RestLeft()
    {
        if (rest is not { } current)
        {
            return TimeSpan.Zero;
        }

        var left = current.Duration - clock.GetElapsedTime(current.Since);
        if (left <= TimeSpan.Zero)
        {
            rest = null;
            return TimeSpan.Zero;
        }

        // Timers count whole milliseconds.
        return TimeSpan.FromMilliseconds(Math.Ceiling(left.TotalMilliseconds));
    }

    /// <summary>
    /// Gets whether nothing runs and nothing can start. Work the level holds back isn't read, so its pool isn't
    /// exhausted. Called under the lock.
    /// </summary>
    private bool IsQueueEmpty() =>
        running.Count == 0
        && (paused || (nextRetryAt is null && !retriesChanged && !releaseParked && !modelsChanged && pools.All(pair =>
            pausedPools.Contains(pair.Key)
            || poolHolds.ContainsKey(pair.Key)
            || (pair.Value.Exhausted && !pair.Value.Stale && pair.Value.Buffer.Count == 0))));

    private void ReportQueueEmpty()
    {
        bool empty;
        lock (gate)
        {
            empty = IsQueueEmpty();
        }

        if (empty)
        {
            QueueEmpty?.Invoke(this, EventArgs.Empty);
        }
    }

    private int Rank(WorkItem workItem) =>
        workItem.Priority >= (int)JobPriority.UserAction ? 2
            : workItem.ItemId is { } itemId && boosted.Contains(itemId) ? 1
            : 0;

    private List<WorkItem> CreateWorkItems(Id<ProcessingJob> jobId, int priority, IReadOnlyList<WorkItemRequest> requests, DateTimeOffset now) =>
        requests.Select(request =>
        {
            if (!handlers.TryGetValue(request.Stage, out var handler))
            {
                throw new ArgumentException($"No stage handler is registered for '{request.Stage}'.", nameof(requests));
            }

            return WorkItem.Create(jobId, request.ItemId, request.Stage, handler.Pool, priority, request.Payload, now);
        }).ToList();

    private void OnNewWork()
    {
        lock (gate)
        {
            foreach (var pool in pools.Values)
            {
                pool.Invalidate();
            }
        }

        Wake();
    }

    private async Task CancelAllAsync(IEnumerable<CancellationTokenSource> cancellations)
    {
        foreach (var cancellation in cancellations)
        {
            try
            {
                await cancellation.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // The work item finished in the meantime.
            }
            catch (AggregateException exception)
            {
                // A callback of one handler's token failed: the other work must still stop, and the cancel be stored.
                LogCancelCallbackFailed(exception);
            }
        }
    }

    private void Wake() => wake.Writer.TryWrite(true);

    /// <summary>
    /// Keeps a job's work from starting while its cancel or pause is stored. Called under the lock; every call needs an
    /// <see cref="EndStop"/>.
    /// </summary>
    private void BeginStop(Id<ProcessingJob> jobId)
    {
        if (!stoppingJobs.TryGetValue(jobId, out var stop))
        {
            stoppingJobs[jobId] = stop = new JobStop();
        }

        stop.Count++;
        foreach (var pool in pools.Values)
        {
            pool.Buffer.RemoveAll(item => item.JobId == jobId);
        }
    }

    private void EndStop(Id<ProcessingJob> jobId)
    {
        JobStop stop;
        lock (gate)
        {
            stop = stoppingJobs[jobId];
            if (--stop.Count > 0)
            {
                return;
            }

            stoppingJobs.Remove(jobId);

            // Work was left out of the buffers meanwhile, and it runs if the stop wasn't stored.
            MarkAllPoolsStale();
        }

        stop.Ended.SetResult();
        Wake();
    }

    /// <summary>
    /// Waits until a cancel or pause of the job is stored (or failed) before stopped work is recorded, so it's recorded
    /// as what the job became: recorded earlier, a job without other work would count as completed.
    /// </summary>
    private async Task<WorkItem> SettleStoppedAsync(WorkItem workItem, WorkItem finished)
    {
        while (true)
        {
            Task ended;
            lock (gate)
            {
                if (!stoppingJobs.TryGetValue(workItem.JobId, out var stop))
                {
                    // A cancelled job's work isn't queued again, also not for a retry.
                    return finished.State == WorkItemState.Queued && cancelledJobs.Contains(workItem.JobId)
                        ? workItem.ChangeState(WorkItemState.Cancelled, clock.GetUtcNow())
                        : finished;
                }

                ended = stop.Ended.Task;
            }

            await ended.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Marks running work as past the point where it can be cancelled, or cancels it if its job is being cancelled.
    /// </summary>
    private bool TryBeginFinalStep(Id<WorkItem> workItemId)
    {
        CancellationTokenSource cancellation;
        lock (gate)
        {
            var work = running[workItemId];
            if (!cancelledJobs.Contains(work.JobId))
            {
                work.IsFinal = true;
                return true;
            }

            cancellation = work.Cancellation;
        }

        cancellation.Cancel();
        return false;
    }

    private void OnPauseChanged() => PauseChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Makes every pool read the queue again. Called under the lock.
    /// </summary>
    private void MarkAllPoolsStale()
    {
        foreach (var pool in pools.Values)
        {
            pool.Invalidate();
        }
    }

    /// <summary>
    /// Gets whether a pause scope (<see cref="AllScope"/>, a <see cref="ResourcePool"/>, a hold or a job ID) is paused. Called
    /// under the lock.
    /// </summary>
    private bool IsScopePaused(object scope) => scope switch
    {
        ResourcePool pool => pausedPools.Contains(pool),
        HoldScope hold => poolHolds.ContainsKey(hold.Pool),
        _ when scope == LevelScope => level == ProcessingLevel.PauseAi,
        Id<ProcessingJob> jobId => pausedJobs.Contains(jobId) || stoppingJobs.ContainsKey(jobId),
        _ => paused,
    };

    /// <summary>
    /// Settles the running work a pause just held: it gets <see cref="StopGracePeriod"/> to finish, and what's still
    /// running and still held then is cancelled, which puts it back in the queue. Work resumed in the meantime runs on.
    /// </summary>
    private void Settle(object scope, Func<RunningWork, bool> heldNow)
    {
        List<RunningWork> works;
        int generation;
        lock (gate)
        {
            generation = pauseGenerations[scope] = pauseGenerations.GetValueOrDefault(scope) + 1;
            works = [.. running.Values.Where(heldNow)];
        }

        if (works.Count > 0)
        {
            _ = SettleAsync(scope, generation, works);
        }
    }

    private async Task SettleAsync(object scope, int generation, List<RunningWork> works)
    {
        try
        {
            var all = Task.WhenAll(works.Select(work => work.Task));
            if (await Task.WhenAny(all, Task.Delay(StopGracePeriod, clock, stopping.Token)).ConfigureAwait(false) == all)
            {
                return;
            }

            List<CancellationTokenSource> toCancel;
            lock (gate)
            {
                // Resumed since (and maybe paused again, with a settle of its own): this pause no longer holds the work.
                toCancel = IsScopePaused(scope) && pauseGenerations[scope] == generation
                    ? [.. works.Where(work => !work.Task.IsCompleted && (scope != LevelScope || !IsExempt(work.JobId, work.Stage))).Select(work => work.Cancellation)]
                    : [];
            }

            if (toCancel.Count > 0)
            {
                LogPausedWorkRequeued(toCancel.Count);
                await CancelAllAsync(toCancel).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            // The library is closing: StopAsync settles the running work.
        }
    }

    private Task[] RunningTasks()
    {
        lock (gate)
        {
            return [.. running.Values.Select(work => work.Task)];
        }
    }

    private async Task RunLoopAsync()
    {
        var token = stopping.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (!paused)
                    {
                        await RefreshWaitingStagesAsync(token).ConfigureAwait(false);
                        await ReleaseParkedAsync(token).ConfigureAwait(false);
                        await LoadBoostedAsync(token).ConfigureAwait(false);
                        await DispatchAsync(token).ConfigureAwait(false);
                        await MarkWaitingForModelAsync(token).ConfigureAwait(false);
                    }

                    await WaitAsync(token).ConfigureAwait(false);
                }
                catch (Exception exception) when (!token.IsCancellationRequested)
                {
                    // E.g. a passing database error: read everything again after a pause.
                    LogDispatcherFailed(exception);
                    lock (gate)
                    {
                        boostChanged = true;
                        modelsChanged = true;
                        retriesChanged = true;
                        foreach (var pool in pools.Values)
                        {
                            pool.Invalidate();
                        }
                    }

                    await Task.Delay(RetryDelay, clock, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>
    /// After a model was installed or deleted (and at the start), finds the stages whose model is missing, and queues
    /// the jobs that waited for a model again. Those whose model is still missing wait again after the dispatch.
    /// </summary>
    private async Task RefreshWaitingStagesAsync(CancellationToken token)
    {
        lock (gate)
        {
            if (!modelsChanged)
            {
                return;
            }

            modelsChanged = false;
        }

        var missing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (stage, purpose) in modelStages)
        {
            if (!await models!.IsInstalledAsync(purpose, token).ConfigureAwait(false))
            {
                missing.Add(stage);
            }
        }

        lock (gate)
        {
            waitingStages = missing;
            foreach (var pool in pools.Values)
            {
                pool.Buffer.RemoveAll(workItem => missing.Contains(workItem.Stage));
                pool.Invalidate();
            }
        }

        var resumed = await Library.Jobs.ResumeWaitingForModelAsync(clock.GetUtcNow(), token).ConfigureAwait(false);
        if (resumed > 0)
        {
            LogJobsResumed(resumed);
        }
    }

    /// <summary>
    /// Puts the jobs that have only work waiting for a model left into <see cref="ProcessingJobState.WaitingForModel"/>.
    /// </summary>
    private async Task MarkWaitingForModelAsync(CancellationToken token)
    {
        List<string> stages;
        lock (gate)
        {
            if (waitingStages.Count == 0)
            {
                return;
            }

            stages = [.. waitingStages];
        }

        var waiting = await Library.Jobs.MarkWaitingForModelAsync(stages, clock.GetUtcNow(), token).ConfigureAwait(false);
        if (waiting > 0)
        {
            LogJobsWaiting(waiting, string.Join(", ", stages));
        }
    }

    /// <summary>
    /// Releases the parked work after a circuit closed, a folder came back Online (and when the scheduler starts), so it
    /// runs again. Work for a provider or folder that's still unavailable is parked again when it fails.
    /// </summary>
    private async Task ReleaseParkedAsync(CancellationToken token)
    {
        lock (gate)
        {
            if (!releaseParked)
            {
                return;
            }

            releaseParked = false;
        }

        int released;
        try
        {
            released = await Library.Jobs.ReleaseParkedAsync(clock.GetUtcNow(), token).ConfigureAwait(false);
        }
        catch
        {
            // Only a release that didn't happen is tried again: releasing parked work for nothing re-runs all of it.
            lock (gate)
            {
                releaseParked = true;
            }

            throw;
        }

        if (released > 0)
        {
            LogParkedReleased(released);
            lock (gate)
            {
                foreach (var pool in pools.Values)
                {
                    pool.Invalidate();
                }
            }
        }
    }

    private void OnCircuitsChanged(object? sender, EventArgs e)
    {
        lock (gate)
        {
            // Read under the lock, so events racing on two threads can't store an older set over a newer one.
            var nowOpen = breaker!.OpenCircuits.Select(circuit => circuit.ProviderId).ToHashSet(StringComparer.Ordinal);
            if (openCircuits.Any(providerId => !nowOpen.Contains(providerId)))
            {
                releaseParked = true;
            }

            openCircuits = nowOpen;
        }

        Wake();
    }

    private void OnModelsChanged(object? sender, EventArgs e)
    {
        lock (gate)
        {
            modelsChanged = true;
        }

        Wake();
    }

    /// <summary>
    /// After <see cref="Boost"/>, reads the boosted items' queued work into the buffers, because it may be far down
    /// the queue.
    /// </summary>
    private async Task LoadBoostedAsync(CancellationToken token)
    {
        List<Id<MediaItem>> itemIds;
        lock (gate)
        {
            if (!boostChanged)
            {
                return;
            }

            boostChanged = false;
            itemIds = [.. boosted];
        }

        if (itemIds.Count == 0)
        {
            return;
        }

        var queued = await Library.Jobs.GetQueuedForItemsAsync(itemIds, token).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        lock (gate)
        {
            // A retry that isn't due yet runs when it's due, boosted or not.
            foreach (var workItem in queued.Where(workItem => workItem.RetryAt is null || workItem.RetryAt <= now))
            {
                var pool = pools[workItem.Pool];
                if (!running.ContainsKey(workItem.Id) && !stoppingJobs.ContainsKey(workItem.JobId) && !waitingStages.Contains(workItem.Stage) && !pool.Buffer.Any(buffered => buffered.Id == workItem.Id))
                {
                    pool.Buffer.Add(workItem);
                }
            }
        }
    }

    /// <summary>
    /// Starts work in every pool until it's at its limit or has nothing queued.
    /// </summary>
    private async Task DispatchAsync(CancellationToken token)
    {
        foreach (var (resource, pool) in pools)
        {
            // Whether a boost was loaded since this pool last started work, so a stream of boosts can't stall it.
            var boostLoaded = false;
            while (!token.IsCancellationRequested && !paused)
            {
                bool readExempt;

                // A boost that came after this pass loaded the boosted work (the view scrolled while a slot was
                // freeing up) decides what runs next, so its work is read in before the next start (MFC-1025).
                bool loadBoost;
                lock (gate)
                {
                    loadBoost = boostChanged && !boostLoaded && pool.Running < pool.Limit;
                }

                if (loadBoost)
                {
                    await LoadBoostedAsync(token).ConfigureAwait(false);
                    boostLoaded = true;
                }

                List<Id<WorkItem>> excluding;
                List<string> excludingStages;
                List<Id<ProcessingJob>> exemptJobs;
                lock (gate)
                {
                    // Checked under the lock, so work can't start after Pause has taken its snapshot of the running work.
                    if (pool.Running >= pool.Limit || paused || pausedPools.Contains(resource) || poolHolds.ContainsKey(resource))
                    {
                        break;
                    }

                    // Work the level doesn't limit may still start, up to the pool's own limit.
                    // A job the user runs now goes before limited work, also when the level allows a start.
                    var onlyExempt = !LevelAllowsStart(resource);
                    readExempt = onlyExempt || (level != ProcessingLevel.FullSpeed && runNowJobs.Count > 0 && !pool.ExemptExhausted);
                    if (level != ProcessingLevel.FullSpeed)
                    {
                        if (TakeNext(pool, item => onlyExempt ? IsExempt(item.JobId, item.Stage) : runNowJobs.Contains(item.JobId)) is { } exempt)
                        {
                            StartWorkItem(exempt, pool);
                            boostLoaded = false;
                            continue;
                        }

                        if (onlyExempt && (pool.ExemptExhausted || (runNowJobs.Count == 0 && !exemptStagePools.Contains(resource))))
                        {
                            break;
                        }
                    }

                    if (readExempt)
                    {
                        // New work during the read clears it again.
                        pool.ExemptExhausted = true;
                    }
                    else if (!pool.Stale && (pool.Buffer.Count > 0 || pool.Exhausted))
                    {
                        var next = TakeNext(pool);
                        if (next is null)
                        {
                            break;
                        }

                        StartWorkItem(next, pool);
                        boostLoaded = false;
                        continue;
                    }

                    pool.Stale &= readExempt;
                    excluding = [.. running.Keys];
                    excludingStages = [.. waitingStages];
                    exemptJobs = [.. runNowJobs];
                }

                if (readExempt)
                {
                    await LoadExemptAsync(resource, pool, excluding, excludingStages, exemptJobs, token).ConfigureAwait(false);
                    boostLoaded = false;
                    continue;
                }

                var page = await Library.Jobs.GetQueuedAsync(resource, PageSize, excluding, excludingStages, clock.GetUtcNow(), token).ConfigureAwait(false);
                lock (gate)
                {
                    // The page replaces the read-ahead, so it stays small; boosted work read by LoadBoostedAsync stays.
                    // So does work the level doesn't limit, or it would be read again and again; at full speed that isn't used.
                    var isLimited = level != ProcessingLevel.FullSpeed;
                    pool.Buffer.RemoveAll(item => Rank(item) != 1 && !(isLimited && IsExempt(item.JobId, item.Stage)));
                    pool.ExemptExhausted &= isLimited;
                    pool.Buffer.AddRange(page.Where(item => !running.ContainsKey(item.Id) && !stoppingJobs.ContainsKey(item.JobId) && !pool.Buffer.Any(buffered => buffered.Id == item.Id)));

                    // A page with only work of jobs being stopped counts as empty; EndStop makes the pool read again.
                    pool.Exhausted = page.All(item => stoppingJobs.ContainsKey(item.JobId));
                }

                // A boost that came during the read is loaded too; the read cleared Stale, so this can't loop.
                boostLoaded = false;
            }
        }
    }

    /// <summary>
    /// Reads queued work the level doesn't limit into a pool's buffer, because it may be far down the queue.
    /// </summary>
    private async Task LoadExemptAsync(
        ResourcePool resource,
        PoolState pool,
        List<Id<WorkItem>> excluding,
        List<string> excludingStages,
        List<Id<ProcessingJob>> exemptJobs,
        CancellationToken token)
    {
        var page = await Library.Jobs.GetQueuedOfAsync(resource, PageSize, exemptJobs, exemptStages, excluding, excludingStages, clock.GetUtcNow(), token).ConfigureAwait(false);
        lock (gate)
        {
            var found = page.Where(item => !running.ContainsKey(item.Id) && !stoppingJobs.ContainsKey(item.JobId) && !pool.Buffer.Any(buffered => buffered.Id == item.Id)).ToList();
            if (found.Count > 0)
            {
                // There may be more, and the buffer no longer starts with the work that comes first in the queue.
                pool.Buffer.AddRange(found);
                pool.ExemptExhausted = false;
                pool.Stale = true;
            }
        }
    }

    /// <summary>
    /// Takes the work item that should run next out of a pool's buffer. Called under the lock.
    /// </summary>
    private WorkItem? TakeNext(PoolState pool, Func<WorkItem, bool>? filter = null)
    {
        var bestIndex = -1;
        for (var i = 0; i < pool.Buffer.Count; i++)
        {
            if (filter?.Invoke(pool.Buffer[i]) != false && (bestIndex < 0 || RunsBefore(pool.Buffer[i], pool.Buffer[bestIndex])))
            {
                bestIndex = i;
            }
        }

        if (bestIndex < 0)
        {
            return null;
        }

        var best = pool.Buffer[bestIndex];
        pool.Buffer.RemoveAt(bestIndex);
        return best;
    }

    // Deleting old jobs is housekeeping: a failure to do it must not fail the work item that triggered it.
    private async Task PruneJobsAsync()
    {
        try
        {
            await JobRetentionPruner.PruneAsync(Library.Jobs, retention, clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogPruneFailed(exception);
        }
    }

    /// <summary>
    /// Starts a work item on the thread pool. Called under the lock, so the work item is registered as running
    /// before it can finish.
    /// </summary>
    private void StartWorkItem(WorkItem workItem, PoolState pool)
    {
        pool.Running++;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(aborting.Token);
        var task = Task.Run(() => RunWorkItemAsync(workItem, pool, cancellation));
        running[workItem.Id] = new RunningWork(task, cancellation, workItem.JobId, workItem.Pool, workItem.Stage);
    }

    private async Task RunWorkItemAsync(WorkItem queued, PoolState pool, CancellationTokenSource cancellation)
    {
        var maybeQueued = false;
        var jobEnded = false;
        try
        {
            var workItem = await Library.Jobs.StartAsync(queued, clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
            if (workItem is null)
            {
                // Not started, e.g. its job was paused first: then it's still queued.
                maybeQueued = true;
                return;
            }

            int releasesBefore;
            lock (gate)
            {
                running[queued.Id].StartedAt = clock.GetTimestamp();
                releasesBefore = releaseRequests;
            }

            var (finished, parkedFor) = await HandleAsync(workItem, cancellation.Token).ConfigureAwait(false);
            if (finished.State != WorkItemState.Completed)
            {
                finished = await SettleStoppedAsync(workItem, finished).ConfigureAwait(false);
            }

            var job = await Library.Jobs.FinishAsync(finished, clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
            maybeQueued = finished.State == WorkItemState.Queued;
            progress.Finished(finished, job);
            if (ProcessingJobStateTransitions.IsFinished(job.State))
            {
                lock (gate)
                {
                    // A job paused while its last work ran finished: it's no longer paused.
                    pausedJobs.Remove(job.Id);
                }

                jobEnded = true;

                await PruneJobsAsync().ConfigureAwait(false);
            }

            if (parkedFor is not null)
            {
                // The circuit may have closed before the parked state was written, so its release missed this one.
                if (!breaker!.IsOpen(parkedFor))
                {
                    lock (gate)
                    {
                        releaseParked = true;
                    }
                }
            }
            else if (finished.IsParked)
            {
                // Parked for its folder: a release asked for while it ran happened before the parked state was written.
                lock (gate)
                {
                    if (releaseRequests != releasesBefore)
                    {
                        releaseParked = true;
                    }
                }
            }
            else if (finished.RetryAt is { } retryAt)
            {
                lock (gate)
                {
                    nextRetryAt = nextRetryAt is { } next && next < retryAt ? next : retryAt;
                }
            }
        }
        catch (Exception exception)
        {
            LogWorkItemNotRecorded(exception, queued.Id.ToString(), queued.Stage);
        }
        finally
        {
            lock (gate)
            {
                // Work that was stopped rather than done needs no rest.
                if (running[queued.Id].StartedAt is { } since && queued.Pool == ResourcePool.Ai && level == ProcessingLevel.SlowDown
                    && !IsExempt(queued.JobId, queued.Stage) && !cancellation.IsCancellationRequested)
                {
                    // Several items may still run from before the level: the longest rest counts.
                    var duration = clock.GetElapsedTime(since);
                    if (duration > RestLeft())
                    {
                        rest = new Rest(clock.GetTimestamp(), duration, queued.JobId);
                    }
                }

                if (jobEnded)
                {
                    runNowJobs.Remove(queued.JobId);
                }

                running.Remove(queued.Id);
                pool.Running--;
                if (maybeQueued)
                {
                    // The pool may have been read while the work counted as running, e.g. after a resume: that read left it out.
                    pool.Invalidate();
                }
            }

            cancellation.Dispose();

            Wake();
        }
    }

    /// <summary>
    /// Runs the stage handler, and returns the work item in its finished state, and the provider it waits for if it's
    /// parked.
    /// </summary>
    private async Task<(WorkItem WorkItem, string? ParkedFor)> HandleAsync(WorkItem workItem, CancellationToken token)
    {
        if (!handlers.TryGetValue(workItem.Stage, out var handler))
        {
            return (workItem.ChangeState(WorkItemState.Failed, clock.GetUtcNow(), $"No stage handler is registered for '{workItem.Stage}'."), null);
        }

        try
        {
            token.ThrowIfCancellationRequested();
            var context = new WorkItemContext(workItem, this) { TryBeginFinalStep = () => TryBeginFinalStep(workItem.Id) };
            await handler.HandleAsync(context, token).ConfigureAwait(false);
            RecordProviderSuccess(workItem.Stage);
            return (workItem.ChangeState(WorkItemState.Completed, clock.GetUtcNow()), null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Paused, or stopped because the library is closing: then it runs again next time. SettleStoppedAsync makes it
            // Cancelled if its job was cancelled.
            return (workItem.ChangeState(WorkItemState.Queued, clock.GetUtcNow()), null);
        }
        catch (Exception exception)
        {
            return await OnFailedAsync(workItem, handler, exception).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Tells the breaker that the providers a stage was seen failing with answered, now that a work item of the stage
    /// completed.
    /// </summary>
    private void RecordProviderSuccess(string stage)
    {
        if (breaker is null)
        {
            return;
        }

        List<string> providerIds;
        lock (gate)
        {
            if (!stageProviders.TryGetValue(stage, out var known))
            {
                return;
            }

            providerIds = [.. known];
        }

        foreach (var providerId in providerIds)
        {
            breaker.RecordSuccess(providerId);
        }
    }

    /// <summary>
    /// Decides what happens to a work item that failed (E05-S04): a transient failure is retried later, a missing model
    /// waits, a failure of an unavailable AI provider is parked until the provider is back, and anything else fails the
    /// work item for good and tells the stage.
    /// </summary>
    private async Task<(WorkItem WorkItem, string? ParkedFor)> OnFailedAsync(WorkItem workItem, IStageHandler handler, Exception exception)
    {
        var error = classifier.Classify(exception);
        var now = clock.GetUtcNow();
        if (error.IsFolderOffline)
        {
            // D188, D025: nothing to retry until the folder is back, and the item keeps its status.
            LogWorkItemWaitsForFolder(workItem.Id.ToString(), workItem.Stage, error.Message);
            return (workItem.Park(error.Category, error.Message, now), null);
        }

        if (error.IsModelMissing)
        {
            // D037: the dispatcher checks the models again, and holds the stage back while the model is missing.
            lock (gate)
            {
                modelsChanged = true;
            }

            LogWorkItemWaitsForModel(workItem.Id.ToString(), workItem.Stage, error.Message);
            return (workItem.ScheduleRetry(now + retryPolicy.MaxDelay, error.Category, error.Message, countsAsRetry: false, now), null);
        }

        if (breaker is not null && error is { IsProviderFailure: true, ProviderId: { } providerId })
        {
            lock (gate)
            {
                if (!stageProviders.TryGetValue(workItem.Stage, out var known))
                {
                    stageProviders[workItem.Stage] = known = new HashSet<string>(StringComparer.Ordinal);
                }

                known.Add(providerId);
            }

            if (breaker.RecordFailure(error))
            {
                LogWorkItemParked(workItem.Id.ToString(), workItem.Stage, providerId);
                return (workItem.Park(error.Category, error.Message, now), providerId);
            }
        }

        if (error.Category == ErrorCategory.Transient && retryPolicy.CanRetry(workItem.RetryCount))
        {
            var delay = retryPolicy.GetDelay(workItem.RetryCount);
            LogWorkItemRetrying(exception, workItem.Id.ToString(), workItem.Stage, workItem.RetryCount + 1, delay.TotalSeconds);
            return (workItem.ScheduleRetry(now + delay, error.Category, error.Message, countsAsRetry: true, now), null);
        }

        LogWorkItemFailed(exception, workItem.Id.ToString(), workItem.Stage, error.Category);
        if (handler is IFailureAwareStage stage)
        {
            try
            {
                await stage.OnFailedAsync(new WorkItemContext(workItem, this), error, aborting.Token).ConfigureAwait(false);
            }
            catch (Exception recordException)
            {
                LogFailureNotRecorded(recordException, workItem.Id.ToString(), workItem.Stage);
            }
        }

        return (workItem.Fail(clock.GetUtcNow(), error.Category, error.Message), null);
    }

    /// <summary>
    /// Waits for new work, or until the next retry is due (E05-S04-T02).
    /// </summary>
    private async Task WaitAsync(CancellationToken token)
    {
        bool refresh;
        DateTimeOffset horizon;
        lock (gate)
        {
            refresh = retriesChanged && !paused;
            horizon = retryHorizon;
            if (refresh)
            {
                retriesChanged = false;
            }
        }

        if (refresh)
        {
            var queued = await Library.Jobs.GetNextRetryAtAsync(horizon, token).ConfigureAwait(false);
            lock (gate)
            {
                // A retry recorded while reading is already in nextRetryAt.
                nextRetryAt = queued is { } read && (nextRetryAt is null || read < nextRetryAt) ? read : nextRetryAt;
            }
        }

        ReportQueueEmpty();

        DateTimeOffset? due;
        TimeSpan restLeft;
        lock (gate)
        {
            due = paused ? null : nextRetryAt;
            var resting = rest is not null && !paused;
            restLeft = resting ? RestLeft() : Timeout.InfiniteTimeSpan;
            if (resting && restLeft == TimeSpan.Zero)
            {
                // It ended after the dispatcher looked.
                return;
            }
        }

        var delay = due is { } at ? at - clock.GetUtcNow() : Timeout.InfiniteTimeSpan;
        if (due is not null && delay <= TimeSpan.Zero)
        {
            OnRetriesDue();
            return;
        }

        var restEndsFirst = restLeft != Timeout.InfiniteTimeSpan && (due is null || restLeft < delay);
        if (restEndsFirst)
        {
            delay = restLeft;
        }

        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
        var woken = wake.Reader.WaitToReadAsync(waiting.Token).AsTask();
        var timer = Task.Delay(delay, clock, waiting.Token);
        var first = await Task.WhenAny(woken, timer).ConfigureAwait(false);
        await waiting.CancelAsync().ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (first == woken)
        {
            wake.Reader.TryRead(out _);
        }
        else if (!restEndsFirst)
        {
            OnRetriesDue();
        }
    }

    /// <summary>
    /// Makes the dispatcher read the queue again, now that a retry is due, and look up the one after it.
    /// </summary>
    private void OnRetriesDue()
    {
        lock (gate)
        {
            // Every pool reads the queue again with a later due time, so it sees every retry due by now.
            retryHorizon = clock.GetUtcNow();
            nextRetryAt = null;
            retriesChanged = true;
            foreach (var pool in pools.Values)
            {
                pool.Invalidate();
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} jobs wait for a model (stages: {Stages})")]
    private partial void LogJobsWaiting(int count, string stages);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} jobs that waited for a model are queued again")]
    private partial void LogJobsResumed(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Work item {WorkItemId} ({Stage}) failed ({Category})")]
    private partial void LogWorkItemFailed(Exception exception, string workItemId, string stage, ErrorCategory category);

    [LoggerMessage(Level = LogLevel.Information, Message = "Work item {WorkItemId} ({Stage}) failed; retry {Retry} in {DelaySeconds:0.0} s")]
    private partial void LogWorkItemRetrying(Exception exception, string workItemId, string stage, int retry, double delaySeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Work item {WorkItemId} ({Stage}) waits for a model: {Reason}")]
    private partial void LogWorkItemWaitsForModel(string workItemId, string stage, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Work item {WorkItemId} ({Stage}) waits until AI provider {ProviderId} is available")]
    private partial void LogWorkItemParked(string workItemId, string stage, string providerId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Work item {WorkItemId} ({Stage}) waits until its folder is online: {Reason}")]
    private partial void LogWorkItemWaitsForFolder(string workItemId, string stage, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} parked work items are queued again")]
    private partial void LogParkedReleased(int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "The stage {Stage} couldn't record the failure of work item {WorkItemId}")]
    private partial void LogFailureNotRecorded(Exception exception, string workItemId, string stage);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Old finished jobs couldn't be deleted")]
    private partial void LogPruneFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The state of work item {WorkItemId} ({Stage}) couldn't be recorded")]
    private partial void LogWorkItemNotRecorded(Exception exception, string workItemId, string stage);

    [LoggerMessage(Level = LogLevel.Error, Message = "A running work item's cancellation callback failed")]
    private partial void LogCancelCallbackFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Processing paused ({Scope})")]
    private partial void LogPaused(string scope);

    [LoggerMessage(Level = LogLevel.Information, Message = "Processing resumed ({Scope})")]
    private partial void LogResumed(string scope);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} running work items were stopped by a pause and are queued again")]
    private partial void LogPausedWorkRequeued(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "The {Pool} pool is held by a running operation")]
    private partial void LogHeld(ResourcePool pool);

    [LoggerMessage(LogLevel.Information, "Job {JobId} runs now, whatever the processing level")]
    private partial void LogRunNow(string jobId);

    [LoggerMessage(Level = LogLevel.Information, Message = "The {Pool} pool is no longer held")]
    private partial void LogReleased(ResourcePool pool);

    // The pause scope of a pool's holds, apart from the pool itself, which is the scope of the user's pause.
    private sealed record HoldScope(ResourcePool Pool);

    /// <summary>
    /// A rest of the AI pool.
    /// </summary>
    /// <param name="Since">When it started, as a timestamp of the clock.</param>
    /// <param name="Duration">How long it lasts.</param>
    /// <param name="JobId">The job whose item it follows.</param>
    private sealed record Rest(long Since, TimeSpan Duration, Id<ProcessingJob> JobId);

    private sealed class PoolHold(JobScheduler scheduler, ResourcePool pool) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                scheduler.ReleasePool(pool);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The job dispatcher failed, and retries in a second")]
    private partial void LogDispatcherFailed(Exception exception);

    /// <summary>
    /// A running work item: its task, and how to cancel it.
    /// </summary>
    /// <param name="Task">Runs the work item and records its result.</param>
    /// <param name="Cancellation">Cancels the handler.</param>
    /// <param name="JobId">The work item's job.</param>
    /// <param name="Pool">The work item's pool.</param>
    /// <param name="Stage">The work item's stage.</param>
    private sealed record RunningWork(Task Task, CancellationTokenSource Cancellation, Id<ProcessingJob> JobId, ResourcePool Pool, string Stage)
    {
        /// <summary>
        /// Gets or sets whether the work passed the point where it can be cancelled (<see cref="WorkItemContext.BeginFinalStep"/>).
        /// </summary>
        public bool IsFinal { get; set; }

        /// <summary>
        /// Gets or sets when the handler started, or the computer woke since, as a timestamp of the clock.
        /// </summary>
        public long? StartedAt { get; set; }
    }

    /// <summary>
    /// A job whose cancel or pause is being stored.
    /// </summary>
    private sealed class JobStop
    {
        /// <summary>
        /// Gets or sets how many cancels and pauses of the job are being stored.
        /// </summary>
        public int Count { get; set; }

        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// A resource pool: its limit, its running count, and its read-ahead buffer.
    /// </summary>
    /// <param name="limit">Concurrency limit.</param>
    private sealed class PoolState(int limit)
    {
        public int Limit { get; set; } = limit;

        public int Running { get; set; }

        public List<WorkItem> Buffer { get; } = [];

        /// <summary>
        /// Gets or sets whether the last read found nothing queued, so the pool waits for new work before reading again.
        /// </summary>
        public bool Exhausted { get; set; }

        /// <summary>
        /// Gets or sets whether work was added since the last read, so the buffer may miss work that should run first.
        /// </summary>
        public bool Stale { get; set; } = true;

        /// <summary>
        /// Gets or sets whether the last read for work the level doesn't limit found nothing outside the buffer.
        /// </summary>
        public bool ExemptExhausted { get; set; }

        /// <summary>
        /// Makes the pool read the queue again.
        /// </summary>
        public void Invalidate()
        {
            Exhausted = false;
            ExemptExhausted = false;
            Stale = true;
        }
    }
}
