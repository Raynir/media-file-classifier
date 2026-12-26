#pragma warning disable RS0030 // simulated stage work in handlers, D756; wall-clock reads in test data or the real clock for the code under test, MFC-1137
using System.Collections.Concurrent;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.TestSupport;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Extensions.Logging.Abstractions;
using static MediaFileClassifier.Infrastructure.Tests.Jobs.JobSchedulerTests;

namespace MediaFileClassifier.Infrastructure.Tests.Jobs;

/// <summary>
/// Tests for pausing and resuming the <see cref="JobScheduler"/> globally, per pool and per job (E05-S05-T01).
/// </summary>
[Collection(TimingTestsCollection.Name)]
public sealed class JobSchedulerPauseTests : IAsyncLifetime
{
    // Ends the waits of held scheduler calls, so a test that fails while it holds one doesn't hang when it stops the scheduler.
    private readonly CancellationTokenSource closing = new();
    private LibraryTestBed bed = null!;
    private JobScheduler? scheduler;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public async ValueTask DisposeAsync()
    {
        await closing.CancelAsync();
        if (scheduler is not null)
        {
            await scheduler.DisposeAsync();
        }

        await bed.DisposeAsync();
        closing.Dispose();
    }

    [Fact]
    public async Task Pause_LetsRunningWorkFinishWithinTheGrace_AndStartsNothingNew()
    {
        using var release = new SemaphoreSlim(0);
        var handler = new TestStageHandler("stage", ResourcePool.Cpu, (_, token) => HoldAsync(release, token));
        // On a fake clock the grace never ends, however slow the machine is.
        Start([handler], cpu: 1, clock: new ManualClock(LibraryTestBed.Start));
        var jobId = await scheduler!.EnqueueJobAsync(Job(JobPriority.Import, Enumerable.Repeat(new WorkItemRequest("stage"), 3)), Token);
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Cpu) == 1, () => $"scheduler.GetRunningCount(ResourcePool.Cpu) == 1; it's {scheduler.GetRunningCount(ResourcePool.Cpu)}");

        scheduler.Pause();
        release.Release(3);
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Cpu) == 0, () => $"scheduler.GetRunningCount(ResourcePool.Cpu) == 0; it's {scheduler.GetRunningCount(ResourcePool.Cpu)}");

        // Paused before the release, and the running count rises before a handler starts: nothing else can be on its way.
        Assert.True(scheduler.IsPaused);
        Assert.Single(handler.Started);
        var states = (await bed.Library.Jobs.GetWorkItemsAsync(jobId, Token)).Select(item => item.State).ToList();
        Assert.Equal(1, states.Count(state => state == WorkItemState.Completed));
        Assert.Equal(2, states.Count(state => state == WorkItemState.Queued));

        scheduler.Resume();
        await bed.Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);
        Assert.Equal(3, handler.Started.Count);
    }

    [Fact]
    public async Task Pause_CancelsWorkStillRunningAfterTheGrace_AndQueuesItAgain_WithoutLosingIt()
    {
        var media = bed.NewItem(0);
        await bed.Library.Items.AddRangeAsync([media], Token);
        var runs = 0;
        var handler = new TestStageHandler("analyze", ResourcePool.Ai, async (context, token) =>
        {
            // The first run is a long analysis; it's interrupted by the pause and redone after Resume.
            if (Interlocked.Increment(ref runs) == 1)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), token);
            }

            var item = (await context.Library.Items.GetAsync(context.WorkItem.ItemId!.Value, token))!;
            item.SetFavorite(true, DateTimeOffset.UtcNow);
            await context.Library.Items.UpdateAsync(item, token);
        });
        var clock = new ManualClock(LibraryTestBed.Start);
        Start([handler], clock: clock);
        var jobId = await scheduler!.EnqueueJobAsync(Job(JobPriority.AiAnalysis, [new WorkItemRequest("analyze", media.Id)]), Token);
        // The handler has started. The running count rises before that: a pause in between queues the work again without
        // calling the handler, so the run after Resume would be the first one, with the long delay.
        await TestWait.UntilAsync(() => Volatile.Read(ref runs) == 1, () => $"1 run started; {runs} are");

        scheduler.Pause();
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 1, () => $"1 grace delays armed; {clock.ActiveTimerCount} are");
        clock.Advance(JobScheduler.StopGracePeriod - TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, scheduler.GetRunningCount(ResourcePool.Ai));
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Ai) == 0, () => $"scheduler.GetRunningCount(ResourcePool.Ai) == 0; it's {scheduler.GetRunningCount(ResourcePool.Ai)}");

        var workItem = Assert.Single(await bed.Library.Jobs.GetWorkItemsAsync(jobId, Token));
        Assert.Equal(WorkItemState.Queued, workItem.State);
        Assert.False(ProcessingJobStateTransitions.IsFinished((await bed.Library.Jobs.GetJobAsync(jobId, Token))!.State));
        Assert.False((await bed.Library.Items.GetAsync(media.Id, Token))!.IsFavorite);

        scheduler.Resume();
        await bed.Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);
        Assert.Equal(2, runs);
        Assert.True((await bed.Library.Items.GetAsync(media.Id, Token))!.IsFavorite);
    }

    [Fact]
    public async Task Pause_CancelsWorkWhoseHandlerHasNotStarted_AndRunsItAfterResume()
    {
        using var start = new SemaphoreSlim(0);
        var held = new TestStageHandler("held", ResourcePool.Cpu);
        var otherRuns = 0;
        var otherCancelled = false;
        var other = new TestStageHandler("other", ResourcePool.Cpu, async (_, token) =>
        {
            if (Interlocked.Increment(ref otherRuns) == 1)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(1), token);
                }
                finally
                {
                    Volatile.Write(ref otherCancelled, true);
                }
            }
        });
        var starts = 0;
        var clock = new ManualClock(LibraryTestBed.Start);
        var library = HookedJobsLibrary.Create(bed.Library, async startAsync =>
        {
            if (Interlocked.Increment(ref starts) == 1)
            {
                await start.WaitAsync(closing.Token);
            }

            return await startAsync();
        });
        Start([held, other], cpu: 2, clock: clock, library: library);
        var heldJobId = await scheduler!.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("held")]), Token);
        await TestWait.UntilAsync(() => Volatile.Read(ref starts) == 1, () => $"1 start; {starts} are");
        var otherJobId = await scheduler.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("other")]), Token);
        await TestWait.UntilAsync(() => Volatile.Read(ref otherRuns) == 1, () => $"1 other run started; {otherRuns} are");

        // The grace ends while the held work is dispatched but its handler hasn't started. Work is cancelled in the order it
        // was dispatched, so once the other work is cancelled, the held work is too.
        scheduler.Pause();
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 1, () => $"1 grace delay armed; {clock.ActiveTimerCount} are");
        clock.Advance(JobScheduler.StopGracePeriod);
        await TestWait.UntilAsync(() => Volatile.Read(ref otherCancelled), () => "the other work to be cancelled");
        start.Release();
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Cpu) == 0, () => $"no running work items; {scheduler.GetRunningCount(ResourcePool.Cpu)} are");
        Assert.Empty(held.Started);
        Assert.Equal(WorkItemState.Queued, Assert.Single(await bed.Library.Jobs.GetWorkItemsAsync(heldJobId, Token)).State);

        scheduler.Resume();
        await bed.Library.Jobs.UntilStateAsync(heldJobId, ProcessingJobState.Completed);
        await bed.Library.Jobs.UntilStateAsync(otherJobId, ProcessingJobState.Completed);
        Assert.Single(held.Started);
    }

    [Fact]
    public async Task ResumeJobAsync_WhileThePauseKeepsWorkFromStarting_RunsThatWork()
    {
        using var start = new SemaphoreSlim(0);
        using var answer = new SemaphoreSlim(0);
        using var read = new SemaphoreSlim(0);
        var answers = new ConcurrentQueue<WorkItem?>();
        var reads = 0;
        var handler = new TestStageHandler("stage", ResourcePool.Cpu);
        var library = HookedJobsLibrary.Create(
            bed.Library,
            async startAsync =>
            {
                await start.WaitAsync(closing.Token);
                var started = await startAsync();
                answers.Enqueue(started);
                await answer.WaitAsync(closing.Token);
                return started;
            },
            async (pool, running) =>
            {
                // Only the reads of the work's own pool that leave the work out, because it still counts as running.
                if (pool == ResourcePool.Cpu && running.Count > 0)
                {
                    Interlocked.Increment(ref reads);
                    await read.WaitAsync(closing.Token);
                }
            });
        Start([handler], cpu: 2, clock: new ManualClock(LibraryTestBed.Start), library: library);
        var jobId = await scheduler!.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("stage")]), Token);
        await TestWait.UntilAsync(() => Volatile.Read(ref reads) == 1, () => $"1 held read; {reads} are");

        // The pause is stored after the work was dispatched and before it was started, so the work stays queued.
        Assert.True(await scheduler.PauseJobAsync(jobId, Token));
        start.Release(2);
        await TestWait.UntilAsync(() => answers.Count == 1, () => $"1 start answered; {answers.Count} are");
        Assert.Null(Assert.Single(answers));

        // The resume's read of the queue leaves the work out, and the work stops counting as running only then.
        Assert.True(await scheduler.ResumeJobAsync(jobId, Token));
        read.Release();
        await TestWait.UntilAsync(() => Volatile.Read(ref reads) == 2, () => $"2 held reads; {reads} are");
        answer.Release(2);
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Cpu) == 0, () => $"no running work items; {scheduler.GetRunningCount(ResourcePool.Cpu)} are");
        read.Release(10);

        await bed.Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);
        Assert.Single(handler.Started);
    }

    [Fact]
    public async Task ResumeWithinTheGrace_LetsRunningWorkRunOn()
    {
        using var release = new SemaphoreSlim(0);
        var handler = new TestStageHandler("stage", ResourcePool.Cpu, (_, token) => HoldAsync(release, token));
        var clock = new ManualClock(LibraryTestBed.Start);
        Start([handler], cpu: 1, clock: clock);
        var jobId = await scheduler!.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("stage")]), Token);
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Cpu) == 1, () => $"scheduler.GetRunningCount(ResourcePool.Cpu) == 1; it's {scheduler.GetRunningCount(ResourcePool.Cpu)}");

        scheduler.Pause();
        scheduler.Resume();
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 1, () => $"1 grace delays armed; {clock.ActiveTimerCount} are");
        clock.Advance(JobScheduler.StopGracePeriod);

        Assert.Equal(1, scheduler.GetRunningCount(ResourcePool.Cpu));
        release.Release();
        await bed.Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);

        // Work cancelled at the end of the grace would have been queued again and started a second time.
        Assert.Single(handler.Started);
    }

    [Fact]
    public async Task PauseResumePause_GivesTheSecondPauseItsFullGrace()
    {
        var handler = new TestStageHandler("stage", ResourcePool.Cpu, (_, token) => Task.Delay(TimeSpan.FromMinutes(1), token));
        var clock = new ManualClock(LibraryTestBed.Start);
        Start([handler], cpu: 1, clock: clock);
        await scheduler!.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("stage")]), Token);
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Cpu) == 1, () => $"scheduler.GetRunningCount(ResourcePool.Cpu) == 1; it's {scheduler.GetRunningCount(ResourcePool.Cpu)}");

        // The first pause's grace ends 2 s in; the second pause, 1.5 s in, gets its grace until 3.5 s.
        scheduler.Pause();
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 1, () => $"1 grace delays armed; {clock.ActiveTimerCount} are");
        clock.Advance(TimeSpan.FromSeconds(1.5));
        scheduler.Resume();
        scheduler.Pause();
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 2, () => $"2 grace delays armed; {clock.ActiveTimerCount} are");
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(1, scheduler.GetRunningCount(ResourcePool.Cpu));
        clock.Advance(TimeSpan.FromSeconds(1));
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Cpu) == 0, () => $"scheduler.GetRunningCount(ResourcePool.Cpu) == 0; it's {scheduler.GetRunningCount(ResourcePool.Cpu)}");
    }

    [Fact]
    public async Task ResumeJobAsync_WithinTheGrace_WhileItsLastWorkRuns_StillFinishesTheJob()
    {
        using var release = new SemaphoreSlim(0);
        var handler = new TestStageHandler("stage", ResourcePool.Cpu, (_, token) => HoldAsync(release, token));
        // On a fake clock the grace never ends, however slow the machine is.
        Start([handler], clock: new ManualClock(LibraryTestBed.Start));
        var jobId = await scheduler!.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("stage")]), Token);
        // The handler has run, so the work is stored as Running. The running count rises before that: a pause in between
        // keeps the work queued (JobRepository.StartAsync, MFC-1115), and the test would no longer cover work that runs on through it.
        await TestWait.UntilAsync(() => handler.Started.Count == 1, () => $"handler.Started.Count == 1; it's {handler.Started.Count}");

        Assert.True(await scheduler.PauseJobAsync(jobId, Token));
        Assert.True(await scheduler.ResumeJobAsync(jobId, Token));
        release.Release();

        await bed.Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);
        Assert.Single(handler.Started);
    }

    [Fact]
    public async Task PausePool_HoldsOnlyThatPool_UntilItsResumed()
    {
        var ai = new TestStageHandler("ai", ResourcePool.Ai);
        var cpu = new TestStageHandler("cpu", ResourcePool.Cpu);
        Start([ai, cpu]);

        scheduler!.PausePool(ResourcePool.Ai);
        var jobId = await scheduler.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("ai"), new WorkItemRequest("cpu"), new WorkItemRequest("cpu")]), Token);
        await TestWait.UntilAsync(() => cpu.Started.Count == 2, () => $"cpu.Started.Count == 2; it's {cpu.Started.Count}");

        // The pool was paused before the work was queued, so the AI item can't have been dispatched.
        Assert.True(scheduler.IsPoolPaused(ResourcePool.Ai));
        Assert.False(scheduler.IsPoolPaused(ResourcePool.Cpu));
        Assert.False(scheduler.IsPaused);
        Assert.Empty(ai.Started);

        scheduler.ResumePool(ResourcePool.Ai);
        await bed.Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);
        Assert.Single(ai.Started);
    }

    [Fact]
    public async Task HoldPool_KeepsThePoolWaiting_UntilEveryHoldIsReleased()
    {
        var ai = new TestStageHandler("ai", ResourcePool.Ai);
        var cpu = new TestStageHandler("cpu", ResourcePool.Cpu);
        Start([ai, cpu]);

        var first = scheduler!.HoldPool(ResourcePool.Ai);
        var second = scheduler.HoldPool(ResourcePool.Ai);
        var jobId = await scheduler.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("ai"), new WorkItemRequest("cpu")]), Token);

        // The user's Resume doesn't end a hold, and releasing one twice doesn't release the other.
        scheduler.ResumePool(ResourcePool.Ai);
        first.Dispose();
        first.Dispose();
        await TestWait.UntilAsync(() => cpu.Started.Count == 1, () => $"1 started cpu item, saw {cpu.Started.Count}");

        Assert.True(scheduler.IsPoolHeld(ResourcePool.Ai));
        Assert.False(scheduler.IsPoolHeld(ResourcePool.Cpu));
        Assert.False(scheduler.IsPoolPaused(ResourcePool.Ai));
        Assert.Empty(ai.Started);

        second.Dispose();
        await bed.Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);
        Assert.False(scheduler.IsPoolHeld(ResourcePool.Ai));
        Assert.Single(ai.Started);
    }

    [Fact]
    public async Task HoldPool_UserPausesMeanwhile_StaysPausedAfterTheRelease()
    {
        var ai = new TestStageHandler("ai", ResourcePool.Ai);
        var cpu = new TestStageHandler("cpu", ResourcePool.Cpu);
        Start([ai, cpu]);

        using (scheduler!.HoldPool(ResourcePool.Ai))
        {
            scheduler.PausePool(ResourcePool.Ai);
        }

        await scheduler.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("ai"), new WorkItemRequest("cpu")]), Token);
        await TestWait.UntilAsync(() => cpu.Started.Count == 1, () => $"1 started cpu item, saw {cpu.Started.Count}");

        Assert.True(scheduler.IsPoolPaused(ResourcePool.Ai));
        Assert.Empty(ai.Started);
    }

    [Fact]
    public async Task PauseJobAsync_HoldsOnlyThatJob_IncludingWorkAddedLater_AndStoresTheState()
    {
        var handler = new TestStageHandler("stage", ResourcePool.Cpu);
        Start([handler], startPaused: true);
        var held = await scheduler!.EnqueueJobAsync(Job(JobPriority.Import, Enumerable.Repeat(new WorkItemRequest("stage"), 2)), Token);
        var other = await scheduler.EnqueueJobAsync(Job(JobPriority.Import, Enumerable.Repeat(new WorkItemRequest("stage"), 2)), Token);

        Assert.True(await scheduler.PauseJobAsync(held, Token));
        Assert.True(await scheduler.EnqueueWorkAsync(held, [new WorkItemRequest("stage")], Token));
        scheduler.Resume();
        await bed.Library.Jobs.UntilStateAsync(other, ProcessingJobState.Completed);

        // The held job was queued first with the same priority: unless it is held, its work runs before the other's.

        Assert.Equal(ProcessingJobState.Paused, (await bed.Library.Jobs.GetJobAsync(held, Token))!.State);
        Assert.DoesNotContain(handler.Started, item => item.JobId == held);
        Assert.Equal(0, await bed.Library.Jobs.CountPendingAsync(Token));

        Assert.True(await scheduler.ResumeJobAsync(held, Token));
        await bed.Library.Jobs.UntilStateAsync(held, ProcessingJobState.Completed);
        Assert.Equal(3, handler.Started.Count(item => item.JobId == held));
    }

    [Fact]
    public async Task PauseJobAsync_WhileItsLastWorkRuns_FinishesTheJobWhenItCompletes()
    {
        using var release = new SemaphoreSlim(0);
        var handler = new TestStageHandler("stage", ResourcePool.Cpu, (_, token) => HoldAsync(release, token));
        // On a fake clock the grace never ends, however slow the machine is.
        Start([handler], clock: new ManualClock(LibraryTestBed.Start));
        var jobId = await scheduler!.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("stage")]), Token);
        // The handler has run, so the work is stored as Running. The running count rises before that: a pause in between
        // keeps the work queued (JobRepository.StartAsync), and the job then never finishes (MFC-1115).
        await TestWait.UntilAsync(() => handler.Started.Count == 1, () => $"handler.Started.Count == 1; it's {handler.Started.Count}");

        Assert.True(await scheduler.PauseJobAsync(jobId, Token));
        release.Release();

        await bed.Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);
    }

    [Fact]
    public async Task PauseJobAsync_AndResumeJobAsync_RefuseJobsInTheWrongState()
    {
        Start([new TestStageHandler("stage", ResourcePool.Cpu)]);
        var finished = await scheduler!.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("stage")]), Token);
        await bed.Library.Jobs.UntilStateAsync(finished, ProcessingJobState.Completed);

        Assert.False(await scheduler.PauseJobAsync(finished, Token));
        Assert.False(await scheduler.PauseJobAsync(Id<ProcessingJob>.New(), Token));
        Assert.False(await scheduler.ResumeJobAsync(finished, Token));
        Assert.False(await scheduler.ResumeJobAsync(Id<ProcessingJob>.New(), Token));
    }

    [Fact]
    public async Task CancelJobAsync_OfAPausedJob_CancelsItsQueuedWork()
    {
        Start([new TestStageHandler("stage", ResourcePool.Cpu)], startPaused: true);
        var jobId = await scheduler!.EnqueueJobAsync(Job(JobPriority.Import, Enumerable.Repeat(new WorkItemRequest("stage"), 2)), Token);
        Assert.True(await scheduler.PauseJobAsync(jobId, Token));

        Assert.True(await scheduler.CancelJobAsync(jobId, Token));

        Assert.Equal(ProcessingJobState.Cancelled, (await bed.Library.Jobs.GetJobAsync(jobId, Token))!.State);
        Assert.All(await bed.Library.Jobs.GetWorkItemsAsync(jobId, Token), item => Assert.Equal(WorkItemState.Cancelled, item.State));
    }

    [Fact]
    public async Task PauseChanged_IsRaisedOncePerChange_AtEveryLevel()
    {
        // The work never ends by itself: a job that finished between Resume and Pause couldn't be paused.
        Start([new TestStageHandler("stage", ResourcePool.Cpu, (_, token) => TestWait.NeverAsync(token))], startPaused: true);
        var jobId = await scheduler!.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("stage")]), Token);
        var raised = 0;
        scheduler.PauseChanged += (_, _) => Interlocked.Increment(ref raised);

        scheduler.Resume();
        scheduler.Resume();
        scheduler.Pause();
        scheduler.Pause();
        scheduler.PausePool(ResourcePool.Io);
        scheduler.PausePool(ResourcePool.Io);
        scheduler.ResumePool(ResourcePool.Io);
        scheduler.ResumePool(ResourcePool.Io);
        await scheduler.PauseJobAsync(jobId, Token);
        await scheduler.PauseJobAsync(jobId, Token);
        await scheduler.ResumeJobAsync(jobId, Token);
        await scheduler.ResumeJobAsync(jobId, Token);

        Assert.Equal(6, raised);
    }

    /// <summary>
    /// Holds a work item until the test releases it. A failed test never does: then the wait ends with the test's cleanup,
    /// where a scheduler on a clock that never moves would wait for the work forever.
    /// </summary>
    private Task HoldAsync(SemaphoreSlim release, CancellationToken token) => release.WaitAsync(token).WaitAsync(closing.Token);

    private void Start(IEnumerable<IStageHandler> handlers, int io = 4, int cpu = 2, int ai = 1, bool startPaused = false, TimeProvider? clock = null, IOpenLibrary? library = null)
    {
        var limits = new Dictionary<ResourcePool, int> { [ResourcePool.Io] = io, [ResourcePool.Cpu] = cpu, [ResourcePool.Ai] = ai };
        scheduler = new JobScheduler(library ?? bed.Library, handlers, limits, new JobProgressTracker(TimeProvider.System), clock ?? TimeProvider.System, NullLogger.Instance);
        scheduler.Start(startPaused);
    }
}
