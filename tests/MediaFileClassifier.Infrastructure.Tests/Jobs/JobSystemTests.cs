#pragma warning disable RS0030 // simulated stage work in handlers, D756; wall-clock reads in test data or the real clock for the code under test, MFC-1137
using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.TestSupport;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Jobs;

/// <summary>
/// Tests for <see cref="JobSystem"/>: restart recovery and the scheduler's lifetime (E05-S01-T05, T06).
/// </summary>
[Collection(TimingTestsCollection.Name)]
public sealed class JobSystemTests : IAsyncLifetime
{
    private readonly InMemorySettingsStore settings = new();
    private readonly ProcessingSettings processing = new(2);
    private LibraryTestBed bed = null!;
    private JobSystem? system;

    private JobProgressTracker Progress { get; } = new(TimeProvider.System);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public async ValueTask DisposeAsync()
    {
        if (system is not null)
        {
            await system.StopAsync();
            system.Dispose();
        }

        await bed.DisposeAsync();
    }

    [Theory]
    [InlineData(ResourcePool.Io, "import")]
    [InlineData(ResourcePool.Ai, "analyze")]
    public async Task StartAsync_AfterTheAppWasKilled_ResumesTheInterruptedWork(ResourcePool pool, string stage)
    {
        // As the killed app left it: one work item done, one running, three queued.
        var job = new ProcessingJob { Id = Id<ProcessingJob>.New(), Type = stage, Description = stage, Priority = (int)JobPriority.Import, CreatedAt = LibraryTestBed.Start };
        var items = Enumerable.Range(0, 5).Select(i => WorkItem.Create(job.Id, null, stage, pool, job.Priority, $"{i}", LibraryTestBed.Start.AddMilliseconds(i))).ToList();
        await bed.Library.Jobs.AddJobAsync(job, items, Token);
        var done = await bed.Library.Jobs.StartAsync(items[0], LibraryTestBed.Start, Token);
        await bed.Library.Jobs.FinishAsync(done!.ChangeState(WorkItemState.Completed, LibraryTestBed.Start), LibraryTestBed.Start, Token);
        await bed.Library.Jobs.StartAsync(items[1], LibraryTestBed.Start, Token);
        await bed.ReopenAsync();

        var handler = new TestStageHandler(stage, pool);
        system = CreateSystem(handler);
        await system.StartAsync(bed.Library, Token);
        await bed.Library.Jobs.UntilStateAsync(job.Id, ProcessingJobState.Completed);

        Assert.Equal(["1", "2", "3", "4"], handler.Started.Select(item => item.Payload).Order());
        var stored = await bed.Library.Jobs.GetWorkItemsAsync(job.Id, Token);
        Assert.All(stored, item => Assert.Equal(WorkItemState.Completed, item.State));
        Assert.Equal(2, stored.Single(item => item.Payload == "1").AttemptCount);
    }

    [Fact]
    public async Task StartAsync_AskModeWithUnfinishedWork_WaitsForResume()
    {
        settings.SetValue(processing.ResumeOnOpen, ResumeMode.Ask);
        var job = new ProcessingJob { Id = Id<ProcessingJob>.New(), Type = "t", Description = "t", CreatedAt = LibraryTestBed.Start };
        await bed.Library.Jobs.AddJobAsync(job, [WorkItem.Create(job.Id, null, "stage", ResourcePool.Cpu, 0, null, LibraryTestBed.Start)], Token);
        var handler = new TestStageHandler("stage", ResourcePool.Cpu);
        system = CreateSystem(handler);

        var scheduler = await system.StartAsync(bed.Library, Token);

        // It starts paused, so nothing can have been dispatched: no need to wait to see that nothing runs.
        Assert.True(scheduler.IsPaused);
        Assert.Empty(handler.Started);
        Assert.Equal(1, await system.CountPendingAsync(Token));

        scheduler.Resume();
        await TestWait.UntilAsync(() => handler.Started.Count == 1, () => $"1 started item, saw {handler.Started.Count}");
    }

    [Fact]
    public async Task StartAsync_KeepPausedOn_RestoresThePauseOfEveryLevel()
    {
        var jobId = await AddJobAsync();

        // The work never ends by itself: a job that finished before the pause couldn't be paused.
        system = CreateSystem(new TestStageHandler("stage", ResourcePool.Cpu, (_, token) => TestWait.NeverAsync(token)));
        var scheduler = await system.StartAsync(bed.Library, Token);
        scheduler.Pause();
        scheduler.PausePool(ResourcePool.Ai);
        Assert.True(await scheduler.PauseJobAsync(jobId, Token));
        await system.StopAsync();
        await bed.ReopenAsync();

        scheduler = await system.StartAsync(bed.Library, Token);

        Assert.True(scheduler.IsPaused);
        Assert.True(scheduler.IsPoolPaused(ResourcePool.Ai));
        Assert.False(scheduler.IsPoolPaused(ResourcePool.Cpu));
        Assert.Equal(ProcessingJobState.Paused, (await bed.Library.Jobs.GetJobAsync(jobId, Token))!.State);
    }

    [Fact]
    public async Task StartAsync_LibraryClosedDuringAHold_StartsWithThePoolRunning()
    {
        system = CreateSystem(new TestStageHandler("stage", ResourcePool.Ai));
        var scheduler = await system.StartAsync(bed.Library, Token);
        var hold = scheduler.HoldPool(ResourcePool.Ai);
        await system.StopAsync();
        hold.Dispose();
        await bed.ReopenAsync();

        scheduler = await system.StartAsync(bed.Library, Token);

        Assert.False(scheduler.IsPoolHeld(ResourcePool.Ai));
        Assert.False(scheduler.IsPoolPaused(ResourcePool.Ai));
        Assert.Empty(bed.Library.Library.Settings.PausedPools);
    }

    [Fact]
    public async Task StartAsync_TheAskFirstWait_IsNotKeptAsAPause()
    {
        settings.SetValue(processing.ResumeOnOpen, ResumeMode.Ask);
        await AddJobAsync();
        system = CreateSystem(new TestStageHandler("stage", ResourcePool.Cpu));
        var scheduler = await system.StartAsync(bed.Library, Token);
        Assert.True(scheduler.IsPaused);

        // A pool paused during the wait saves the pause, but the wait itself isn't the user's.
        scheduler.PausePool(ResourcePool.Ai);
        await system.StopAsync();
        await bed.ReopenAsync();
        settings.SetValue(processing.ResumeOnOpen, ResumeMode.Automatic);

        scheduler = await system.StartAsync(bed.Library, Token);

        Assert.False(scheduler.IsPaused);
        Assert.True(scheduler.IsPoolPaused(ResourcePool.Ai));
    }

    [Fact]
    public async Task StartAsync_KeepPausedOn_AfterResume_StartsUnpaused()
    {
        system = CreateSystem(new TestStageHandler("stage", ResourcePool.Cpu));
        var scheduler = await system.StartAsync(bed.Library, Token);
        scheduler.Pause();
        scheduler.PausePool(ResourcePool.Io);
        scheduler.Resume();
        scheduler.ResumePool(ResourcePool.Io);
        await system.StopAsync();
        await bed.ReopenAsync();

        scheduler = await system.StartAsync(bed.Library, Token);

        Assert.False(scheduler.IsPaused);
        Assert.False(scheduler.IsPoolPaused(ResourcePool.Io));
    }

    [Fact]
    public async Task StartAsync_KeepPausedOff_OpensWithNothingPaused_AndForgetsThePause()
    {
        var jobId = await AddJobAsync();

        // The work doesn't end before the restart: a job that finished before the pause couldn't be paused.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TestStageHandler("stage", ResourcePool.Cpu, (_, token) => release.Task.WaitAsync(token));
        system = CreateSystem(handler);
        var scheduler = await system.StartAsync(bed.Library, Token);
        scheduler.Pause();
        scheduler.PausePool(ResourcePool.Cpu);
        Assert.True(await scheduler.PauseJobAsync(jobId, Token));
        await system.StopAsync();
        var startedBefore = handler.Started.Count;
        release.SetResult();
        await bed.ReopenAsync();
        settings.SetValue(processing.KeepPausedAfterRestart, false);

        scheduler = await system.StartAsync(bed.Library, Token);

        Assert.False(scheduler.IsPaused);
        Assert.False(scheduler.IsPoolPaused(ResourcePool.Cpu));
        await TestWait.UntilAsync(() => handler.Started.Count == startedBefore + 1, () => $"{startedBefore + 1} started items, saw {handler.Started.Count}");

        // Turning the setting back on later doesn't bring back the old pause.
        await system.StopAsync();
        await bed.ReopenAsync();
        settings.SetValue(processing.KeepPausedAfterRestart, true);
        Assert.False((await system.StartAsync(bed.Library, Token)).IsPaused);
    }

    [Fact]
    public async Task StartAsync_AskModeWithNothingPending_DoesNotPause()
    {
        settings.SetValue(processing.ResumeOnOpen, ResumeMode.Ask);
        system = CreateSystem(new TestStageHandler("stage", ResourcePool.Cpu));

        Assert.False((await system.StartAsync(bed.Library, Token)).IsPaused);
    }

    [Fact]
    public async Task StopAsync_ClearsTheCurrentScheduler()
    {
        system = CreateSystem(new TestStageHandler("stage", ResourcePool.Cpu));
        await system.StartAsync(bed.Library, Token);

        await system.StopAsync();

        Assert.Null(system.Current);
        Assert.Equal(0, await system.CountPendingAsync(Token));
    }

    [Fact]
    public async Task StopAsync_DuringHeavyProcessing_StopsWithinSeconds_AndResumesWithoutLosingWork()
    {
        // Every third item is slow, like an AI call, and runs until it's cancelled; the others are quick. Each commits
        // one write at the end.
        var media = Enumerable.Range(0, 120).Select(bed.NewItem).ToList();
        await bed.Library.Items.AddRangeAsync(media, Token);
        static bool IsSlow(WorkItem workItem) => int.Parse(workItem.Payload!, CultureInfo.InvariantCulture) % 3 == 0;
        async Task Work(WorkItemContext context, CancellationToken token)
        {
            await Task.Delay(IsSlow(context.WorkItem) ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds(20), token);
            var item = (await context.Library.Items.GetAsync(context.WorkItem.ItemId!.Value, token))!;
            item.SetFavorite(true, DateTimeOffset.UtcNow);
            await context.Library.Items.UpdateAsync(item, token);
        }

        // The grace period runs on a fake clock (MFC-1129), so the test moves through it instead of waiting 2 s.
        var clock = new ManualClock(LibraryTestBed.Start);
        var handler = new TestStageHandler("work", ResourcePool.Cpu, Work);
        system = CreateSystem(processing, clock, handler);
        var scheduler = await system.StartAsync(bed.Library, Token);
        var jobId = await scheduler.EnqueueJobAsync(
            JobSchedulerTests.Job(JobPriority.Import, media.Select((item, index) => new WorkItemRequest("work", item.Id, $"{index}"))),
            Token);

        // Stop while it is busy: a slow item has started, and it runs until it's stopped.
        await TestWait.UntilAsync(
            () => handler.Started.Any(IsSlow),
            () => $"a slow item to start, saw {handler.Started.Count} started items");

        // The running work gets the grace period to finish: the slow work outlasts it, so the stop waits until it's
        // over, then cancels the slow work instead of awaiting it.
        var stopping = system.StopAsync();
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 1, () => $"the grace delay to be armed; {clock.ActiveTimerCount} armed");
        clock.Advance(JobScheduler.StopGracePeriod - TimeSpan.FromMilliseconds(1));
        Assert.False(stopping.IsCompleted, "The stop finished before the grace period was over.");
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await stopping.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), Token);
        await bed.ReopenAsync();

        Assert.True((await bed.Library.Maintenance.CheckIntegrityAsync(Token)).IsOk);
        var stored = await bed.Library.Jobs.GetWorkItemsAsync(jobId, Token);
        Assert.DoesNotContain(stored, item => item.State == WorkItemState.Running);
        foreach (var workItem in stored)
        {
            // Completed work has its result; work that was stopped left none.
            var item = await bed.Library.Items.GetAsync(workItem.ItemId!.Value, Token);
            Assert.Equal(workItem.State == WorkItemState.Completed, item!.IsFavorite);
        }

        Assert.Contains(stored, item => item.State == WorkItemState.Queued);
    }

    [Fact]
    public async Task StartAsync_SeedsTheProgressFromTheLibrary_AndStopAsyncClearsIt()
    {
        var job = new ProcessingJob { Id = Id<ProcessingJob>.New(), Type = "import", Description = "Import", Priority = (int)JobPriority.Import, CreatedAt = LibraryTestBed.Start };
        var items = Enumerable.Range(0, 5).Select(i => WorkItem.Create(job.Id, null, "stage", ResourcePool.Cpu, job.Priority, null, LibraryTestBed.Start)).ToList();
        await bed.Library.Jobs.AddJobAsync(job, items, Token);
        var done = await bed.Library.Jobs.StartAsync(items[0], LibraryTestBed.Start, Token);
        await bed.Library.Jobs.FinishAsync(done!.ChangeState(WorkItemState.Completed, LibraryTestBed.Start), LibraryTestBed.Start, Token);
        settings.SetValue(processing.ResumeOnOpen, ResumeMode.Ask);

        system = CreateSystem(new TestStageHandler("stage", ResourcePool.Cpu));
        await system.StartAsync(bed.Library, Token);

        var progress = Assert.Single(Progress.Current.Jobs);
        Assert.Equal(job.Id, progress.JobId);
        Assert.Equal(new StageProgress("stage", 5, 1, 0, true), Assert.Single(progress.Stages));

        await system.StopAsync();

        Assert.Same(ProgressSummary.Empty, Progress.Current);
    }

    [Fact]
    public void GetPoolLimits_UsesSettingsOrTheDefaults()
    {
        var hardwareDefault = new ProcessingSettings(6);
        var defaults = CreateSystem(hardwareDefault).GetPoolLimits();
        settings.SetValue(processing.IoConcurrency, 2);
        settings.SetValue(processing.CpuConcurrency, 3);
        settings.SetValue(processing.AiConcurrency, 4);
        var configured = CreateSystem().GetPoolLimits();

        Assert.Equal(4, defaults[ResourcePool.Io]);
        Assert.Equal(6, defaults[ResourcePool.Cpu]);
        Assert.Equal(1, defaults[ResourcePool.Ai]);
        Assert.Equal(2, configured[ResourcePool.Io]);
        Assert.Equal(3, configured[ResourcePool.Cpu]);
        Assert.Equal(4, configured[ResourcePool.Ai]);
    }

    [Fact]
    public async Task ChangingAPoolLimit_AppliesToTheRunningSchedulerWithoutARestart()
    {
        system = CreateSystem(new TestStageHandler("stage", ResourcePool.Cpu));
        var scheduler = await system.StartAsync(bed.Library, Token);
        Assert.Equal(2, scheduler.GetPoolLimit(ResourcePool.Cpu));

        settings.SetValue(processing.CpuConcurrency, 5);
        settings.SetValue(processing.IoConcurrency, 1);
        settings.SetValue(processing.AiConcurrency, 3);

        Assert.Equal(5, scheduler.GetPoolLimit(ResourcePool.Cpu));
        Assert.Equal(1, scheduler.GetPoolLimit(ResourcePool.Io));
        Assert.Equal(3, scheduler.GetPoolLimit(ResourcePool.Ai));
    }

    [Fact]
    public async Task RaisingTheLimit_StartsMoreQueuedWorkAtOnce_AndResettingGoesBackToTheRecommendedLimit()
    {
        var job = new ProcessingJob { Id = Id<ProcessingJob>.New(), Type = "t", Description = "t", CreatedAt = LibraryTestBed.Start };
        var items = Enumerable.Range(0, 4).Select(index => WorkItem.Create(job.Id, null, "stage", ResourcePool.Cpu, 0, index.ToString(CultureInfo.InvariantCulture), LibraryTestBed.Start)).ToList();
        await bed.Library.Jobs.AddJobAsync(job, items, Token);
        settings.SetValue(processing.CpuConcurrency, 1);
        var gate = new TaskCompletionSource();
        var handler = new TestStageHandler("stage", ResourcePool.Cpu, (_, _) => gate.Task);
        system = CreateSystem(handler);
        var scheduler = await system.StartAsync(bed.Library, Token);
        await TestWait.UntilAsync(() => handler.Started.Count == 1, () => $"1 started item, saw {handler.Started.Count}");
        Assert.Equal(1, scheduler.GetPoolLimit(ResourcePool.Cpu));
        Assert.Single(handler.Started);

        settings.SetValue(processing.CpuConcurrency, 3);
        await TestWait.UntilAsync(() => handler.Started.Count == 3, () => $"3 started items, saw {handler.Started.Count}");
        settings.Reset([processing.CpuConcurrency]);

        Assert.Equal(2, scheduler.GetPoolLimit(ResourcePool.Cpu));
        gate.SetResult();
    }

    [Fact]
    public async Task ALimitChangedBeforeAnyLibraryOpens_IsUsedWhenOneDoes()
    {
        system = CreateSystem();
        settings.SetValue(processing.AiConcurrency, 2);

        var scheduler = await system.StartAsync(bed.Library, Token);

        Assert.Equal(2, scheduler.GetPoolLimit(ResourcePool.Ai));
    }

    [Fact]
    public async Task Level_AppliesWithoutARestart_AndTheLimiterFollowsTheLibrary()
    {
        var limiter = new FakeLimiter(ProcessingLevel.PauseAi);
        var handler = new TestStageHandler("stage", ResourcePool.Ai);
        settings.SetValue(processing.IoConcurrency, 8);
        system = CreateSystem(limiter, handler);
        var scheduler = await system.StartAsync(bed.Library, Token);
        var jobId = await scheduler.EnqueueJobAsync(new JobRequest("t", "t", JobPriority.Import, [new WorkItemRequest("stage")]), Token);
        Assert.True(limiter.IsStarted);
        Assert.Equal(0, scheduler.GetPoolLimit(ResourcePool.Ai));
        Assert.Equal(2, scheduler.GetPoolLimit(ResourcePool.Io));

        // A setting changed meanwhile keeps the level.
        settings.SetValue(processing.IoConcurrency, 4);
        Assert.Equal(1, scheduler.GetPoolLimit(ResourcePool.Io));
        Assert.Empty(handler.Started);

        limiter.Set(ProcessingLimitState.FullSpeed);
        await bed.Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);
        Assert.Equal(4, scheduler.GetPoolLimit(ResourcePool.Io));
        Assert.False(scheduler.IsPaused);

        await system.StopAsync();
        Assert.False(limiter.IsStarted);
    }

    [Fact]
    public async Task IgnoredLimits_ApplyAgain_WhenTheQueueIsEmpty()
    {
        var limiter = new FakeLimiter(ProcessingLevel.PauseAi);
        using var release = new SemaphoreSlim(0);
        var handler = new TestStageHandler("stage", ResourcePool.Ai, (_, token) => release.WaitAsync(token));
        system = CreateSystem(limiter, handler);
        var scheduler = await system.StartAsync(bed.Library, Token);
        await scheduler.EnqueueJobAsync(new JobRequest("t", "t", JobPriority.Import, [new WorkItemRequest("stage"), new WorkItemRequest("stage")]), Token);

        limiter.IgnoreLimits();
        await TestWait.UntilAsync(() => handler.Started.Count == 1, () => "1 started item");
        release.Release(1);
        await TestWait.UntilAsync(() => handler.Started.Count == 2, () => "2 started items");
        Assert.True(limiter.Current.IsIgnored);

        release.Release(1);
        await TestWait.UntilAsync(() => !limiter.Current.IsIgnored, () => "the limits apply again");
        await TestWait.UntilAsync(() => scheduler.GetPoolLimit(ResourcePool.Ai) == 0, () => "AI is held again");
    }

    [Fact]
    public async Task Schedule_EndsAndStartsAiWorkOnTime()
    {
        // The hours are 11:00 to 13:00, and it's 12:00.
        var clock = new ManualClock(LibraryTestBed.Start, TimeZoneInfo.Utc);
        using var limiter = CreateScheduleLimiter(clock, new TimeOnly(11, 0), new TimeOnly(13, 0));
        using var release = new SemaphoreSlim(0);
        var handler = new TestStageHandler("stage", ResourcePool.Ai, (_, token) => release.WaitAsync(token));
        system = CreateSystem(limiter, clock, handler);
        var scheduler = Assert.IsType<JobScheduler>(await system.StartAsync(bed.Library, Token));
        var jobId = await scheduler.EnqueueJobAsync(new JobRequest("t", "t", JobPriority.Import, [new WorkItemRequest("stage")]), Token);
        await TestWait.UntilAsync(() => handler.Started.Count == 1, () => "1 started item");

        // The running item gets the grace period, then goes back to the queue.
        clock.Advance(TimeSpan.FromHours(1));
        await TestWait.UntilAsync(() => clock.ActiveTimerCount == 2, () => "the grace period is armed beside the limiter's timer");
        Assert.Equal(1, scheduler.GetRunningCount(ResourcePool.Ai));
        clock.Advance(JobScheduler.StopGracePeriod);
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Ai) == 0, () => "nothing running");

        clock.Advance(TimeSpan.FromHours(22) - JobScheduler.StopGracePeriod - TimeSpan.FromMilliseconds(1));
        Assert.Equal(0, scheduler.GetPoolLimit(ResourcePool.Ai));
        Assert.Single(handler.Started);

        clock.Advance(1);
        await TestWait.UntilAsync(() => handler.Started.Count == 2, () => "the item runs again");
        release.Release(1);
        await bed.Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);
    }

    [Fact]
    public async Task Schedule_RunNowRunsOneJob_AndTheUsersPauseOutlastsTheStart()
    {
        // The hours start at 13:00, and it's 12:00.
        settings.SetValue(processing.IoConcurrency, 8);
        var clock = new ManualClock(LibraryTestBed.Start, TimeZoneInfo.Utc);
        using var limiter = CreateScheduleLimiter(clock, new TimeOnly(13, 0), new TimeOnly(14, 0));
        using var release = new SemaphoreSlim(0);
        var handler = new TestStageHandler("stage", ResourcePool.Ai, (_, token) => release.WaitAsync(token));
        system = CreateSystem(limiter, clock, handler);
        var scheduler = await system.StartAsync(bed.Library, Token);
        var waiting = await scheduler.EnqueueJobAsync(new JobRequest("t", "t", JobPriority.Import, [new WorkItemRequest("stage")]), Token);
        var now = await scheduler.EnqueueJobAsync(new JobRequest("t", "t", JobPriority.Import, [new WorkItemRequest("stage")]), Token);

        // Only AI work waits. A quarter of 8 would be 2.
        Assert.Equal(0, scheduler.GetPoolLimit(ResourcePool.Ai));
        Assert.Equal(8, scheduler.GetPoolLimit(ResourcePool.Io));

        Assert.True(await scheduler.RunNowAsync(now, Token));
        release.Release(1);
        await bed.Library.Jobs.UntilStateAsync(now, ProcessingJobState.Completed);
        Assert.Single(handler.Started);

        scheduler.Pause();
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(ProcessingLimitState.FullSpeed, limiter.Current);
        Assert.True(scheduler.IsPaused);
        Assert.Single(handler.Started);

        scheduler.Resume();
        release.Release(1);
        await bed.Library.Jobs.UntilStateAsync(waiting, ProcessingJobState.Completed);
    }

    [Fact]
    public async Task Schedule_AfterALibrarySwitch_HoldsOnlyAiInTheNextLibrary_UntilTheHoursStart()
    {
        // The hours start at 13:00, and it's 12:00.
        settings.SetValue(processing.IoConcurrency, 8);
        var clock = new ManualClock(LibraryTestBed.Start, TimeZoneInfo.Utc);
        using var limiter = CreateScheduleLimiter(clock, new TimeOnly(13, 0), new TimeOnly(14, 0));
        var handler = new TestStageHandler("stage", ResourcePool.Ai);
        system = CreateSystem(limiter, clock, handler);
        await using var next = await LibraryTestBed.CreateAsync();
        await system.StartAsync(bed.Library, Token);

        // "Ignore the limits" isn't carried over.
        limiter.IgnoreLimits();
        var scheduler = await system.StartAsync(next.Library, Token);
        try
        {
            Assert.Equal((ProcessingLimitReason.Schedule, true, false), (limiter.Current.Reason, limiter.Current.FilesAtFullSpeed, limiter.Current.IsIgnored));
            Assert.Equal(0, scheduler.GetPoolLimit(ResourcePool.Ai));
            Assert.Equal(8, scheduler.GetPoolLimit(ResourcePool.Io));
            var jobId = await scheduler.EnqueueJobAsync(new JobRequest("t", "t", JobPriority.Import, [new WorkItemRequest("stage")]), Token);
            clock.Advance(TimeSpan.FromHours(1) - TimeSpan.FromMilliseconds(1));
            Assert.Empty(handler.Started);

            clock.Advance(1);
            await next.Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);
        }
        finally
        {
            // Before its library closes.
            await system.StopAsync();
        }
    }

    private ProcessingLimiter CreateScheduleLimiter(ManualClock clock, TimeOnly from, TimeOnly to)
    {
        settings.SetValue(ThrottlingSettings.ScheduleOn, true);
        settings.SetValue(ThrottlingSettings.ScheduleFrom, from);
        settings.SetValue(ThrottlingSettings.ScheduleTo, to);
        return new ProcessingLimiter(
            new FakePowerStatus(), new FakeUserActivityMonitor(clock), new FakeFullScreenMonitor(), () => settings, clock, NullLogger<ProcessingLimiter>.Instance);
    }

    private JobSystem CreateSystem(params IStageHandler[] handlers) => CreateSystem(processing, handlers);

    private async Task<Id<ProcessingJob>> AddJobAsync()
    {
        var job = new ProcessingJob { Id = Id<ProcessingJob>.New(), Type = "t", Description = "t", CreatedAt = LibraryTestBed.Start };
        await bed.Library.Jobs.AddJobAsync(job, [WorkItem.Create(job.Id, null, "stage", ResourcePool.Cpu, 0, null, LibraryTestBed.Start)], Token);
        return job.Id;
    }

    private JobSystem CreateSystem(ProcessingSettings definitions, params IStageHandler[] handlers) =>
        CreateSystem(definitions, TimeProvider.System, handlers);

    private JobSystem CreateSystem(ProcessingSettings definitions, TimeProvider clock, params IStageHandler[] handlers) =>
        new(handlers, () => settings, definitions, Progress, clock, NullLogger<JobSystem>.Instance);

    private JobSystem CreateSystem(IProcessingLimiter limiter, params IStageHandler[] handlers) =>
        CreateSystem(limiter, TimeProvider.System, handlers);

    private JobSystem CreateSystem(IProcessingLimiter limiter, TimeProvider clock, params IStageHandler[] handlers) =>
        new(handlers, () => settings, processing, Progress, clock, NullLogger<JobSystem>.Instance, limiter: limiter);

    internal sealed class FakeLimiter(ProcessingLevel level) : IProcessingLimiter
    {
        private readonly ProcessingLimitState limited = new(level, ProcessingLimitReason.Battery);
        private volatile ProcessingLimitState current = new(level, ProcessingLimitReason.Battery);

        public event EventHandler? Changed;

        public event EventHandler? Resumed
        {
            add { }
            remove { }
        }

        public ProcessingLimitState Current => current;

        public bool IsStarted { get; private set; }

        public void Start() => IsStarted = true;

        public void Stop() => IsStarted = false;

        public void IgnoreLimits() => Set(ProcessingLimitState.FullSpeed with { IsIgnored = true });

        public void UseLimitsAgain() => Set(limited);

        public void Set(ProcessingLimitState state)
        {
            current = state;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
