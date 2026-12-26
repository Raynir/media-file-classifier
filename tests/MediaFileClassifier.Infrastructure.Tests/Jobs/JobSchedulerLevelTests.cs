using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Jobs;

/// <summary>
/// Tests for the processing levels of <see cref="JobScheduler"/> (E05-S06-T04).
/// </summary>
public sealed class JobSchedulerLevelTests : IAsyncLifetime
{
    private static readonly TimeSpan Millisecond = TimeSpan.FromMilliseconds(1);

    private readonly ManualClock clock = new(LibraryTestBed.Start);
    private readonly SemaphoreSlim release = new(0);
    private LibraryTestBed bed = null!;
    private JobScheduler scheduler = null!;
    private int queueEmpty;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public async ValueTask DisposeAsync()
    {
        // The scheduler's grace period runs on the manual clock, so nothing may still wait for a release.
        release.Release(1000);
        if (scheduler is not null)
        {
            await scheduler.DisposeAsync();
        }

        await bed.DisposeAsync();
        release.Dispose();
    }

    [Theory]
    [InlineData(ProcessingLevel.FullSpeed, 4, 9, 2)]
    [InlineData(ProcessingLevel.SlowDown, 1, 2, 1)]
    [InlineData(ProcessingLevel.PauseAi, 1, 2, 0)]
    public void Level_LowersThePoolLimits(ProcessingLevel level, int io, int cpu, int ai)
    {
        Start([], level, io: 4, cpu: 9, ai: 2);

        Assert.Equal(io, scheduler.GetPoolLimit(ResourcePool.Io));
        Assert.Equal(cpu, scheduler.GetPoolLimit(ResourcePool.Cpu));
        Assert.Equal(ai, scheduler.GetPoolLimit(ResourcePool.Ai));
    }

    [Fact]
    public void PauseAi_WithFilesAtFullSpeed_LimitsOnlyAi()
    {
        Start([], io: 4, cpu: 9, ai: 2);

        scheduler.SetLevel(ProcessingLevel.PauseAi, keepFilesAtFullSpeed: true);
        Assert.Equal((4, 9, 0), Limits());
        scheduler.SetLevel(ProcessingLevel.PauseAi);
        Assert.Equal((1, 2, 0), Limits());
        scheduler.SetLevel(ProcessingLevel.PauseAi, keepFilesAtFullSpeed: true);
        Assert.Equal((4, 9, 0), Limits());

        (int Io, int Cpu, int Ai) Limits() =>
            (scheduler.GetPoolLimit(ResourcePool.Io), scheduler.GetPoolLimit(ResourcePool.Cpu), scheduler.GetPoolLimit(ResourcePool.Ai));
    }

    [Fact]
    public async Task PauseAi_WithFilesAtFullSpeed_RunsAllFileJobs_AndNoAi()
    {
        var cpu = Handler("cpu", ResourcePool.Cpu);
        var ai = Handler("ai", ResourcePool.Ai);
        Start([cpu, ai], ProcessingLevel.PauseAi, cpu: 4);
        await EnqueueAsync("ai", 1);
        var files = await EnqueueAsync("cpu", 5);
        await StartedAsync(cpu, 1);

        scheduler.SetLevel(ProcessingLevel.PauseAi, keepFilesAtFullSpeed: true);
        await StartedAsync(cpu, 4);

        release.Release(5);
        await CompletedAsync(files);
        Assert.Empty(ai.Started);
    }

    [Fact]
    public async Task SlowDown_RunningFileWorkFinishes_AndFewerStartAfterIt()
    {
        var cpu = Handler("cpu", ResourcePool.Cpu);
        Start([cpu], cpu: 4);
        var jobId = await EnqueueAsync("cpu", 6);
        await StartedAsync(cpu, 4);

        scheduler.SetLevel(ProcessingLevel.SlowDown);
        release.Release(3);
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Cpu) == 1, () => "1 running");
        Assert.Equal(4, cpu.Started.Count);

        release.Release(1);
        await StartedAsync(cpu, 5);
        Assert.Equal(1, scheduler.GetRunningCount(ResourcePool.Cpu));

        scheduler.SetLevel(ProcessingLevel.FullSpeed);
        await StartedAsync(cpu, 6);
        release.Release(2);
        await CompletedAsync(jobId);
        Assert.Equal(6, cpu.Started.Count);
    }

    [Fact]
    public async Task SlowDown_AiRestsAfterAnItemForAsLongAsItTook()
    {
        var ai = Handler("ai", ResourcePool.Ai);
        Start([ai], ProcessingLevel.SlowDown, ai: 3);
        await EnqueueAsync("ai", 2);
        await FinishFirstAsync(ai, TimeSpan.FromMinutes(10));

        clock.Advance(TimeSpan.FromMinutes(10) - Millisecond);
        Assert.Single(ai.Started);
        Assert.Equal(1, clock.ActiveTimerCount);

        clock.Advance(Millisecond);
        await StartedAsync(ai, 2);
    }

    [Fact]
    public async Task Rest_EndsAtOnce_WhenTheLevelGoesBackToFullSpeed()
    {
        var ai = Handler("ai", ResourcePool.Ai);
        Start([ai], ProcessingLevel.SlowDown);
        await EnqueueAsync("ai", 2);
        await FinishFirstAsync(ai, TimeSpan.FromHours(1));

        scheduler.SetLevel(ProcessingLevel.FullSpeed);

        await StartedAsync(ai, 2);
    }

    [Fact]
    public async Task Rest_EndsAtOnce_WhenItsJobIsCancelled()
    {
        var ai = Handler("ai", ResourcePool.Ai);
        Start([ai], ProcessingLevel.SlowDown);
        var first = await EnqueueAsync("ai", 2);
        await FinishFirstAsync(ai, TimeSpan.FromHours(1));
        var second = await EnqueueAsync("ai", 1);

        Assert.True(await scheduler.CancelJobAsync(first, Token));

        await StartedAsync(ai, 2);
        Assert.Equal(second, ai.Started.Last().JobId);
    }

    [Fact]
    public async Task Rest_DoesntDelayClosingTheLibrary()
    {
        var ai = Handler("ai", ResourcePool.Ai);
        Start([ai], ProcessingLevel.SlowDown);
        await EnqueueAsync("ai", 2);
        await FinishFirstAsync(ai, TimeSpan.FromHours(1));

        await scheduler.StopAsync().WaitAsync(TimeSpan.FromSeconds(30), Token);

        Assert.Single(ai.Started);
    }

    [Fact]
    public async Task TimeAsleep_IsNeitherWorkToRestFrom_NorLessThanARest()
    {
        var ai = Handler("ai", ResourcePool.Ai);
        Start([ai], ProcessingLevel.SlowDown);
        await EnqueueAsync("ai", 3);
        await StartedAsync(ai, 1);

        // Asleep for 8 hours during the item, which then takes one more minute.
        clock.Advance(TimeSpan.FromHours(8));
        scheduler.OnResumed();
        await FinishFirstAsync(ai, TimeSpan.FromMinutes(1));
        await AdvanceUntilStartedAsync(ai, 2, TimeSpan.FromMinutes(2));

        // Asleep during a rest.
        clock.Advance(TimeSpan.FromHours(1));
        release.Release(1);
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 1, () => "the rest is armed");
        scheduler.OnResumed();
        await StartedAsync(ai, 3);
    }

    [Fact]
    public async Task PauseAi_GivesTheRunningItemTheGracePeriod_ThenQueuesItAgain()
    {
        var ai = Handler("ai", ResourcePool.Ai);
        var cpu = new TestStageHandler("cpu", ResourcePool.Cpu);
        Start([ai, cpu]);
        var jobId = await EnqueueAsync("ai", 1);
        await StartedAsync(ai, 1);

        scheduler.SetLevel(ProcessingLevel.PauseAi);
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 1, () => "the grace period is armed");
        clock.Advance(JobScheduler.StopGracePeriod - Millisecond);
        Assert.Equal(1, scheduler.GetRunningCount(ResourcePool.Ai));
        clock.Advance(Millisecond);
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Ai) == 0, () => "nothing running");

        // File and thumbnail work goes on, and it isn't the user's pause or an import's hold.
        await CompletedAsync(await EnqueueAsync("cpu", 1));
        Assert.Single(ai.Started);
        Assert.False(scheduler.IsPoolPaused(ResourcePool.Ai));
        Assert.False(scheduler.IsPoolHeld(ResourcePool.Ai));

        scheduler.SetLevel(ProcessingLevel.SlowDown);
        await StartedAsync(ai, 2);
        release.Release(1);
        await CompletedAsync(jobId);
    }

    [Fact]
    public async Task PauseAi_ThatEndsWithinTheGracePeriod_LeavesTheItemRunning()
    {
        var ai = Handler("ai", ResourcePool.Ai);
        Start([ai]);
        var jobId = await EnqueueAsync("ai", 1);
        await StartedAsync(ai, 1);

        scheduler.SetLevel(ProcessingLevel.PauseAi);
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 1, () => "the grace period is armed");
        scheduler.SetLevel(ProcessingLevel.FullSpeed);
        clock.Advance(JobScheduler.StopGracePeriod);
        release.Release(1);

        await CompletedAsync(jobId);
        Assert.Single(ai.Started);
    }

    [Fact]
    public async Task RunNow_RunsOnlyThatJob_WithoutRests_WhileAiIsHeld()
    {
        var ai = new TestStageHandler("ai", ResourcePool.Ai);
        Start([ai], ProcessingLevel.PauseAi);

        // Far down the queue: more work than one read of it comes first.
        var waiting = await EnqueueAsync("ai", 70, JobPriority.UserAction);
        var chosen = await EnqueueAsync("ai", 3, JobPriority.Import);

        Assert.True(await scheduler.RunNowAsync(chosen, Token));

        await CompletedAsync(chosen);
        Assert.Equal(3, ai.Started.Count);
        Assert.All(ai.Started, item => Assert.Equal(chosen, item.JobId));
        Assert.Equal(ProcessingJobState.Queued, (await bed.Library.Jobs.GetJobAsync(waiting, Token))!.State);
        await TestWait.UntilAsync(() => !scheduler.IsRunNow(chosen), () => "the job no longer runs now");
        Assert.Equal(0, scheduler.GetPoolLimit(ResourcePool.Ai));
    }

    [Fact]
    public async Task RunNow_DuringARest_StartsAtOnce_AndTheRestGoesOnForOthers()
    {
        var ai = Handler("ai", ResourcePool.Ai);
        Start([ai], ProcessingLevel.SlowDown);
        await EnqueueAsync("ai", 2);
        await FinishFirstAsync(ai, TimeSpan.FromHours(1));
        var chosen = await EnqueueAsync("ai", 2);

        await scheduler.RunNowAsync(chosen, Token);
        release.Release(2);
        await CompletedAsync(chosen);

        Assert.Equal(3, ai.Started.Count);
        await AdvanceUntilStartedAsync(ai, 4, TimeSpan.FromHours(2));
    }

    [Fact]
    public async Task RunNow_AtSlowDown_GoesBeforeOlderWork_WhenARestIsOver()
    {
        var ai = Handler("ai", ResourcePool.Ai);
        Start([ai], ProcessingLevel.SlowDown);

        // More than one read of the queue, so the chosen job's work isn't in it.
        var older = await EnqueueAsync("ai", 70);
        await StartedAsync(ai, 1);
        var chosen = await EnqueueAsync("ai", 3);
        await scheduler.RunNowAsync(chosen, Token);

        release.Release(4);
        await CompletedAsync(chosen);

        // The first item took no time, so no rest held the older job back.
        Assert.All(ai.Started.Skip(1).Take(3), item => Assert.Equal(chosen, item.JobId));
        await StartedAsync(ai, 5);
        Assert.Equal(older, ai.Started.Last().JobId);
    }

    [Fact]
    public async Task RunNow_SecondCallThatFails_KeepsTheFirst()
    {
        Start([new TestStageHandler("ai", ResourcePool.Ai)], ProcessingLevel.PauseAi);
        scheduler.PausePool(ResourcePool.Ai);
        var chosen = await EnqueueAsync("ai", 1);
        Assert.True(await scheduler.RunNowAsync(chosen, Token));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scheduler.RunNowAsync(chosen, cancelled.Token));

        Assert.True(scheduler.IsRunNow(chosen));
    }

    [Fact]
    public async Task RunNow_DuringTheGracePeriod_LetsTheRunningItemFinish()
    {
        var ai = Handler("ai", ResourcePool.Ai);
        Start([ai]);
        var jobId = await EnqueueAsync("ai", 1);
        await StartedAsync(ai, 1);
        scheduler.SetLevel(ProcessingLevel.PauseAi);
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 1, () => "the grace period is armed");

        await scheduler.RunNowAsync(jobId, Token);
        clock.Advance(JobScheduler.StopGracePeriod);
        release.Release(1);

        await CompletedAsync(jobId);
        Assert.Single(ai.Started);
    }

    [Fact]
    public async Task RunNow_DoesntLiftTheUsersPause()
    {
        var ai = new TestStageHandler("ai", ResourcePool.Ai);
        var cpu = new TestStageHandler("cpu", ResourcePool.Cpu);
        Start([ai, cpu], ProcessingLevel.PauseAi);
        scheduler.PausePool(ResourcePool.Ai);
        var chosen = await EnqueueAsync("ai", 1);

        await scheduler.RunNowAsync(chosen, Token);
        await CompletedAsync(await EnqueueAsync("cpu", 1));
        Assert.Empty(ai.Started);

        scheduler.ResumePool(ResourcePool.Ai);
        await CompletedAsync(chosen);
    }

    [Fact]
    public async Task RunNow_UnknownFinishedOrCancelledJob_ChangesNothing()
    {
        var ai = new TestStageHandler("ai", ResourcePool.Ai);
        Start([ai]);
        var finished = await EnqueueAsync("ai", 1);
        await CompletedAsync(finished);
        scheduler.SetLevel(ProcessingLevel.PauseAi);
        var cancelled = await EnqueueAsync("ai", 1);
        await scheduler.CancelJobAsync(cancelled, Token);

        foreach (var jobId in new[] { finished, cancelled, Id<ProcessingJob>.New() })
        {
            Assert.False(await scheduler.RunNowAsync(jobId, Token));
            Assert.False(scheduler.IsRunNow(jobId));
        }
    }

    [Fact]
    public async Task ExemptStage_StartsBesideLimitedWork()
    {
        var import = Handler("import", ResourcePool.Io);
        var export = new ExemptHandler("export");
        Start([import, export], ProcessingLevel.SlowDown, io: 4);
        await EnqueueAsync("import", 70, JobPriority.UserAction);
        await StartedAsync(import, 1);

        await CompletedAsync(await EnqueueAsync("export", 1));

        Assert.Single(import.Started);
    }

    [Fact]
    public async Task QueueEmpty_IsRaised_OnlyWhenNothingCanRun()
    {
        var ai = new TestStageHandler("ai", ResourcePool.Ai);
        var cpu = Handler("cpu", ResourcePool.Cpu);
        Start([ai, cpu], ProcessingLevel.PauseAi);

        // AI work the level holds back could run at full speed, so the queue isn't empty.
        var held = await EnqueueAsync("ai", 1);
        var files = await EnqueueAsync("cpu", 1);
        await StartedAsync(cpu, 1);
        Volatile.Write(ref queueEmpty, 0);
        release.Release(1);
        await CompletedAsync(files);

        // The second job needs later passes of the dispatcher, which would have reported the first one's end.
        var more = await EnqueueAsync("cpu", 1);
        await StartedAsync(cpu, 2);
        Assert.Equal(0, Volatile.Read(ref queueEmpty));
        release.Release(1);
        await CompletedAsync(more);

        // Work the user paused can't run.
        await scheduler.PauseJobAsync(held, Token);
        scheduler.SetLevel(ProcessingLevel.FullSpeed);
        await TestWait.UntilAsync(() => Volatile.Read(ref queueEmpty) > 0, () => "the queue is reported empty");
        Assert.Empty(ai.Started);
    }

    private TestStageHandler Handler(string stage, ResourcePool pool) => new(stage, pool, (_, token) => release.WaitAsync(token));

    private void Start(IEnumerable<IStageHandler> handlers, ProcessingLevel level = ProcessingLevel.FullSpeed, int io = 4, int cpu = 2, int ai = 1)
    {
        var limits = new Dictionary<ResourcePool, int> { [ResourcePool.Io] = io, [ResourcePool.Cpu] = cpu, [ResourcePool.Ai] = ai };
        scheduler = new JobScheduler(bed.Library, handlers, limits, new JobProgressTracker(clock), clock, NullLogger.Instance, level: level);
        scheduler.QueueEmpty += (_, _) => Interlocked.Increment(ref queueEmpty);
        scheduler.Start(startPaused: false);
    }

    private Task<Id<ProcessingJob>> EnqueueAsync(string stage, int count, JobPriority priority = JobPriority.Import) =>
        scheduler.EnqueueJobAsync(new JobRequest("t", "t", priority, [.. Enumerable.Repeat(new WorkItemRequest(stage), count)]), Token);

    private Task CompletedAsync(Id<ProcessingJob> jobId) => bed.Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);

    private static Task StartedAsync(TestStageHandler handler, int count) =>
        TestWait.UntilAsync(() => handler.Started.Count == count, () => $"{count} started items, saw {handler.Started.Count}");

    // In steps, because the clock may move just before the dispatcher arms its timer.
    private Task AdvanceUntilStartedAsync(TestStageHandler handler, int count, TimeSpan limit)
    {
        var step = limit / 100;
        var advanced = TimeSpan.Zero;
        return TestWait.UntilAsync(
            () =>
            {
                if (handler.Started.Count < count && advanced < limit)
                {
                    clock.Advance(step);
                    advanced += step;
                }

                return handler.Started.Count == count;
            },
            () => $"{count} started items, saw {handler.Started.Count}");
    }

    // Runs the first item for a time on the clock, and waits until the pool rests.
    private async Task FinishFirstAsync(TestStageHandler handler, TimeSpan duration)
    {
        await StartedAsync(handler, 1);
        clock.Advance(duration);
        release.Release(1);
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 1, () => $"the rest is armed; {clock.ActiveTimerCount} timers are");
    }

    private sealed class ExemptHandler(string stage) : ILimitExemptStage
    {
        public string Stage => stage;

        public ResourcePool Pool => ResourcePool.Io;

        public Task HandleAsync(WorkItemContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
