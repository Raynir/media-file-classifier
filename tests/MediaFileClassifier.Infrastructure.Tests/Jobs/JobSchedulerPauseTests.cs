#pragma warning disable RS0030 // simulated stage work in handlers, D756; wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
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
    private LibraryTestBed bed = null!;
    private JobScheduler? scheduler;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public async ValueTask DisposeAsync()
    {
        if (scheduler is not null)
        {
            await scheduler.DisposeAsync();
        }

        await bed.DisposeAsync();
    }

    [Fact]
    public async Task Pause_LetsRunningWorkFinishWithinTheGrace_AndStartsNothingNew()
    {
        using var release = new SemaphoreSlim(0);
        var handler = new TestStageHandler("stage", ResourcePool.Cpu, (_, token) => release.WaitAsync(token));
        Start([handler], cpu: 1);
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
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Ai) == 1, () => $"scheduler.GetRunningCount(ResourcePool.Ai) == 1; it's {scheduler.GetRunningCount(ResourcePool.Ai)}");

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
    public async Task ResumeWithinTheGrace_LetsRunningWorkRunOn()
    {
        using var release = new SemaphoreSlim(0);
        var handler = new TestStageHandler("stage", ResourcePool.Cpu, (_, token) => release.WaitAsync(token));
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
        var handler = new TestStageHandler("stage", ResourcePool.Cpu, (_, token) => release.WaitAsync(token));
        Start([handler]);
        var jobId = await scheduler!.EnqueueJobAsync(Job(JobPriority.Import, [new WorkItemRequest("stage")]), Token);
        // The handler has run, so the work is stored as Running. The running count rises before that: a pause in between
        // keeps the work queued (JobRepository.StartAsync), and the job then never finishes (MFC-1115).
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
        var handler = new TestStageHandler("stage", ResourcePool.Cpu, (_, token) => release.WaitAsync(token));
        Start([handler]);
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
        Start([new TestStageHandler("stage", ResourcePool.Cpu)], startPaused: true);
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

    private void Start(IEnumerable<IStageHandler> handlers, int io = 4, int cpu = 2, int ai = 1, bool startPaused = false, TimeProvider? clock = null)
    {
        var limits = new Dictionary<ResourcePool, int> { [ResourcePool.Io] = io, [ResourcePool.Cpu] = cpu, [ResourcePool.Ai] = ai };
        scheduler = new JobScheduler(bed.Library, handlers, limits, new JobProgressTracker(TimeProvider.System), clock ?? TimeProvider.System, NullLogger.Instance);
        scheduler.Start(startPaused);
    }
}
