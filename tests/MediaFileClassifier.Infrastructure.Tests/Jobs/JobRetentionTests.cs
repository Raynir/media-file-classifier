using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Jobs;

/// <summary>
/// Tests for how long finished jobs are kept by <see cref="JobScheduler"/> (E05-S03-T04).
/// </summary>
public sealed class JobRetentionTests : IAsyncLifetime
{
    private static readonly JobRetention KeepOne = new(1, TimeSpan.FromDays(30));

    private readonly ManualClock clock = new(LibraryTestBed.Start.AddHours(1));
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
    public async Task AJobThatFinishes_PrunesOldFinishedJobs_ButKeepsItself()
    {
        var old = await AddFinishedJobAsync(LibraryTestBed.Start);
        var older = await AddFinishedJobAsync(LibraryTestBed.Start.AddMinutes(-5));
        var handler = new TestStageHandler("stage", ResourcePool.Cpu);
        scheduler = new JobScheduler(bed.Library, [handler], new Dictionary<ResourcePool, int> { [ResourcePool.Cpu] = 1 }, new JobProgressTracker(clock), clock, NullLogger.Instance, retention: KeepOne);
        scheduler.Start(startPaused: false);

        var jobId = await scheduler.EnqueueJobAsync(JobSchedulerTests.Job(JobPriority.Import, [new WorkItemRequest("stage")]), Token);

        await TestWait.UntilAsync(
            async token => (await bed.Library.Jobs.GetJobAsync(old, token), await bed.Library.Jobs.GetJobAsync(older, token)),
            jobs => jobs is (null, null),
            jobs => $"both old jobs to be pruned; still there: {(jobs.Item1 is null ? 0 : 1) + (jobs.Item2 is null ? 0 : 1)}");
        Assert.Equal(ProcessingJobState.Completed, (await bed.Library.Jobs.GetJobAsync(jobId, Token))!.State);
    }

    [Fact]
    public async Task OpeningALibrary_PrunesOldFinishedJobs_AndLeavesUnfinishedOnes()
    {
        var old = await AddFinishedJobAsync(LibraryTestBed.Start);
        var newest = await AddFinishedJobAsync(LibraryTestBed.Start.AddMinutes(5));
        var waiting = new ProcessingJob { Id = Id<ProcessingJob>.New(), Type = "t", Description = "t", CreatedAt = LibraryTestBed.Start };
        await bed.Library.Jobs.AddJobAsync(waiting, [WorkItem.Create(waiting.Id, null, "other", ResourcePool.Cpu, 0, null, LibraryTestBed.Start)], Token);

        // Opened paused (Ask mode with pending work), so the waiting job's work item can't run (MFC-1133). Run, it
        // fails for want of a handler, becomes the newest finished job, and the KeepOne prune after it deletes
        // `newest`: the test is about the prune on open only.
        var processing = new ProcessingSettings(1);
        var settings = new InMemorySettingsStore();
        settings.SetValue(processing.ResumeOnOpen, ResumeMode.Ask);
        using var system = new JobSystem(
            [new TestStageHandler("stage", ResourcePool.Cpu)],
            () => settings,
            processing,
            new JobProgressTracker(clock),
            clock,
            NullLogger<JobSystem>.Instance,
            retention: KeepOne);

        var scheduler = await system.StartAsync(bed.Library, Token);
        Assert.True(scheduler.IsPaused);
        await system.StopAsync();

        Assert.Null(await bed.Library.Jobs.GetJobAsync(old, Token));
        Assert.NotNull(await bed.Library.Jobs.GetJobAsync(newest, Token));
        var stillWaiting = await bed.Library.Jobs.GetJobAsync(waiting.Id, Token);
        Assert.NotNull(stillWaiting);
        Assert.False(ProcessingJobStateTransitions.IsFinished(stillWaiting.State));
    }

    [Fact]
    public async Task OpeningALibrary_PrunesJobsFinishedOverTheMaxAgeAgo_AndKeepsTheRest()
    {
        var keepMany = new JobRetention(100, TimeSpan.FromDays(30));
        var now = clock.GetUtcNow();
        var tooOld = await AddFinishedJobAsync(now - TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));
        var justInside = await AddFinishedJobAsync(now - TimeSpan.FromDays(30) + TimeSpan.FromMinutes(1));
        using var system = new JobSystem(
            [new TestStageHandler("stage", ResourcePool.Cpu)],
            () => new InMemorySettingsStore(),
            new ProcessingSettings(1),
            new JobProgressTracker(clock),
            clock,
            NullLogger<JobSystem>.Instance,
            retention: keepMany);

        await system.StartAsync(bed.Library, Token);
        await system.StopAsync();

        Assert.Null(await bed.Library.Jobs.GetJobAsync(tooOld, Token));
        Assert.NotNull(await bed.Library.Jobs.GetJobAsync(justInside, Token));
    }

    private async Task<Id<ProcessingJob>> AddFinishedJobAsync(DateTimeOffset finishedAt)
    {
        var job = new ProcessingJob { Id = Id<ProcessingJob>.New(), Type = "t", Description = "t", CreatedAt = finishedAt };
        var item = WorkItem.Create(job.Id, null, "stage", ResourcePool.Cpu, 0, null, finishedAt);
        await bed.Library.Jobs.AddJobAsync(job, [item], Token);
        var running = await bed.Library.Jobs.StartAsync(item, finishedAt, Token);
        await bed.Library.Jobs.FinishAsync(running!.ChangeState(WorkItemState.Completed, finishedAt), finishedAt, Token);
        return job.Id;
    }
}
