using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Libraries;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Jobs;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Analysis.Pipeline;
using MediaFileClassifier.UseCases.Import;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Libraries;

/// <summary>
/// Tests that items registered just before a library closes are analyzed when it's opened again (E02-S08-T02), with real
/// libraries, the real job system and the real batcher.
/// </summary>
public sealed class AutoAnalyzeSwitchingTests : IAsyncLifetime
{
    private readonly ManualClock clock = new(LibraryTestBed.Start);
    private readonly InMemorySettingsStore settings = new() { IsLibraryOpen = true };
    private readonly TaskCompletionSource mayRegister = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource registered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource mayFinish = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private LibraryTestBed family = null!;
    private LibraryTestBed archive = null!;
    private MediaItem item = null!;
    private JobSystem jobs = null!;
    private LibrarySession session = null!;
    private AutoAnalyzeBatcher batcher = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        family = await LibraryTestBed.CreateAsync();
        archive = await LibraryTestBed.CreateAsync();
        item = family.NewItem(1);
        await family.Library.DisposeAsync();
        await archive.Library.DisposeAsync();

        var import = new TestStageHandler("import", ResourcePool.Io, async (context, _) =>
        {
            started.TrySetResult();
            await mayRegister.Task;
            await context.Library.Items.AddRangeAsync([item], CancellationToken.None);
            await new AutoAnalyzeHandler(batcher).Handle(new MediaItemRegistered(item.Id, item.FolderId, context.Scheduler), CancellationToken.None);
            registered.TrySetResult();
            await mayFinish.Task;
        });
        var analysis = new TestStageHandler(AnalysisStages.Item, ResourcePool.Ai, (_, token) => TestWait.NeverAsync(token));
        jobs = new JobSystem([import, analysis], () => settings, new ProcessingSettings(2), new JobProgressTracker(clock), clock, NullLogger<JobSystem>.Instance, stopHandlers: () => [batcher]);
        session = new LibrarySession(jobs);
        batcher = new AutoAnalyzeBatcher(settings, new AnalyzeSender(jobs), clock, NullLogger<AutoAnalyzeBatcher>.Instance);
        await session.SetCurrentAsync(await OpenAsync(family));
        await jobs.Current!.EnqueueJobAsync(new JobRequest("import", "import", JobPriority.Import, [new WorkItemRequest("import")]), Token);
        await started.Task.WaitAsync(TestWait.DefaultTimeout, Token);
    }

    public async ValueTask DisposeAsync()
    {
        mayRegister.TrySetResult();
        mayFinish.TrySetResult();
        await session.DisposeAsync();
        batcher.Dispose();
        jobs.Dispose();
        await family.DisposeAsync();
        await archive.DisposeAsync();
    }

    [Fact]
    public async Task Switch_WhileAnItemWaitsForItsBatch_QueuesItInTheClosedLibrary()
    {
        mayRegister.SetResult();
        await registered.Task.WaitAsync(TestWait.DefaultTimeout, Token);
        mayFinish.SetResult();

        await session.SetCurrentAsync(await OpenAsync(archive)).WaitAsync(TestWait.DefaultTimeout, Token);
        await session.SetCurrentAsync(null);

        await AssertQueuedInFamilyOnlyAsync();
    }

    [Fact]
    public async Task Switch_WhenAnItemIsRegisteredWhileTheJobsStop_QueuesItInTheClosedLibrary()
    {
        var next = await OpenAsync(archive);
        var switching = session.SetCurrentAsync(next);
        await TestWait.UntilAsync(() => ReferenceEquals(session.Current, next) && jobs.Current is null, () => "the jobs didn't start to stop");
        mayRegister.SetResult();
        await registered.Task.WaitAsync(TestWait.DefaultTimeout, Token);

        // The batch's time ends while the jobs still stop.
        clock.Advance(AutoAnalyzeBatcher.Delay);
        mayFinish.SetResult();
        await switching.WaitAsync(TestWait.DefaultTimeout, Token);
        await session.SetCurrentAsync(null);

        await AssertQueuedInFamilyOnlyAsync();
    }

    [Fact]
    public async Task Quit_WhileAnItemWaitsForItsBatch_QueuesIt()
    {
        mayRegister.SetResult();
        await registered.Task.WaitAsync(TestWait.DefaultTimeout, Token);
        mayFinish.SetResult();

        await session.DisposeAsync();

        await AssertQueuedInFamilyOnlyAsync();
    }

    private static Task<IOpenLibrary> OpenAsync(LibraryTestBed bed) => bed.Store.OpenAsync(bed.Temporary.LibraryDirectory, Token);

    private static async Task<IReadOnlyList<Id<MediaItem>>> GetQueuedAsync(LibraryTestBed bed)
    {
        await using var library = await OpenAsync(bed);
        var queued = new List<Id<MediaItem>>();
        foreach (var job in await library.Jobs.GetUnfinishedJobsAsync(Token))
        {
            queued.AddRange((await library.Jobs.GetWorkItemsAsync(job.Id, Token)).Where(work => work.Stage == AnalysisStages.Item).Select(work => work.ItemId!.Value));
        }

        return queued;
    }

    private async Task AssertQueuedInFamilyOnlyAsync()
    {
        Assert.Equal([item.Id], await GetQueuedAsync(family));
        Assert.Empty(await GetQueuedAsync(archive));
    }

    private sealed class AnalyzeSender(JobSystem jobs) : FakeSender
    {
        public override async Task<TResponse> Send<TResponse>(MediatR.IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            (TResponse)(object)(await new AnalyzeItemsCommandHandler(jobs, NullLogger<AnalyzeItemsCommandHandler>.Instance).Handle((AnalyzeItemsCommand)(object)request, cancellationToken))!;
    }
}
