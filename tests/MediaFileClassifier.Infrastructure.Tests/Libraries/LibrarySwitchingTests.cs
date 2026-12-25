using System.Collections.Concurrent;
using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Libraries;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Jobs;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.WaitingImport;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Libraries;

/// <summary>
/// Tests for switching libraries with real libraries and the real job system (E02-S08-T02).
/// </summary>
public sealed partial class LibrarySwitchingTests : IAsyncLifetime
{
    private readonly ManualClock clock = new(LibraryTestBed.Start);
    private readonly LibraryWorkRegistry work = new();
    private readonly PackageExports exports = new();
    private readonly PackageImports imports = new();
    private string? failStartOf;
    private LibraryTestBed family = null!;
    private LibraryTestBed archive = null!;
    private JobSystem jobs = null!;
    private LibrarySession session = null!;
    private LibrarySwitcher switcher = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Family => family.Temporary.LibraryDirectory;

    private string Archive => archive.Temporary.LibraryDirectory;

    public async ValueTask InitializeAsync()
    {
        family = await LibraryTestBed.CreateAsync();
        archive = await LibraryTestBed.CreateAsync();

        // The switcher opens them itself.
        await family.Library.DisposeAsync();
        await archive.Library.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (session is not null)
        {
            // Work a failed test left running gets its grace period, so the failure is reported and nothing hangs.
            var closing = session.DisposeAsync().AsTask();
            await PumpAsync(closing.ContinueWith(_ => true, TaskScheduler.Default));
            await closing;
            switcher.Dispose();
            jobs.Dispose();
        }

        await family.DisposeAsync();
        await archive.DisposeAsync();
    }

    [Fact]
    public async Task Switch_DuringAnImport_LosesNothing_AndTheImportResumesWhenReopened()
    {
        var imported = new ConcurrentQueue<string>();
        var hold = true;
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Start(new TestStageHandler("import", ResourcePool.Io, async (context, token) =>
        {
            var number = int.Parse(context.WorkItem.Payload!, CultureInfo.InvariantCulture);
            if (number == 2 && Volatile.Read(ref hold))
            {
                blocked.TrySetResult();
                await TestWait.NeverAsync(token);
            }

            await context.Library.Items.AddRangeAsync([family.NewItem(number)], token);
            imported.Enqueue(context.WorkItem.Payload!);
        }));
        await SwitchAsync(Family);
        var job = await EnqueueAsync("import", 5);
        await blocked.Task.WaitAsync(TestWait.DefaultTimeout, Token);

        var toArchive = await SwitchAsync(Archive);
        Volatile.Write(ref hold, false);
        var stored = await ReadClosedAsync(family, async library => await library.Jobs.CountPendingAsync(Token));
        var back = await SwitchAsync(Family);
        await session.Current!.Jobs.UntilStateAsync(job, ProcessingJobState.Completed);

        Assert.Equal(Family, toArchive.Left!.LibraryDirectory);
        Assert.InRange(toArchive.Left.ContinuingItems, 1, 5);
        Assert.InRange(stored, 1, toArchive.Left.ContinuingItems);
        Assert.Equal(0, back.Left!.ContinuingItems);
        Assert.Equal(["0", "1", "2", "3", "4"], imported.Order());
        Assert.Equal(5, await session.Current.Items.CountAsync(MediaItemFilter.All, Token));
    }

    [Fact]
    public async Task Switch_DuringAnAnalysis_NothingWritesToTheOldLibraryAfterwards_AndItsLockIsFree()
    {
        var started = new TaskCompletionSource<IOpenLibrary>(TaskCreationOptions.RunContinuationsAsynchronously);
        Start(new TestStageHandler("analyze", ResourcePool.Ai, async (context, token) =>
        {
            started.TrySetResult(context.Library);
            await TestWait.NeverAsync(token);
        }));
        await SwitchAsync(Family);
        await EnqueueAsync("analyze", 3);
        var old = await started.Task.WaitAsync(TestWait.DefaultTimeout, Token);

        await SwitchAsync(Archive);

        Assert.Equal(Archive, jobs.Current!.Library.Layout.RootDirectory);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => old.Items.AddRangeAsync([family.NewItem(1)], Token));

        // Opening it takes the lock; every item is queued, none is left running.
        var states = await ReadClosedAsync(family, async library => await library.Jobs.CountUnfinishedWorkAsync(Token));
        Assert.Equal(3, states.Sum(count => count.State == WorkItemState.Queued ? count.Count : 0));
    }

    [Fact]
    public async Task Switch_DuringAnAiRest_DoesntWaitForIt_AndTheAnalysisGoesOnWhenReopened()
    {
        var limiter = new JobSystemTests.FakeLimiter(ProcessingLevel.SlowDown);
        var analyzed = new ConcurrentQueue<string>();
        Start(limiter, new TestStageHandler("analyze", ResourcePool.Ai, (context, _) =>
        {
            // Hours of work, so the rest after it is far longer than the switch's grace period.
            clock.Advance(analyzed.IsEmpty ? TimeSpan.FromHours(5) : TimeSpan.Zero);
            analyzed.Enqueue(context.WorkItem.Payload!);
            return Task.CompletedTask;
        }));
        await SwitchAsync(Family);
        var job = await EnqueueAsync("analyze", 2);
        await TestWait.UntilAsync(() => analyzed.Count == 1, () => $"{analyzed.Count} analyzed");

        await switcher.SwitchAsync(Archive, token => archive.Store.OpenAsync(Archive, token), Token).WaitAsync(TestWait.DefaultTimeout, Token);
        Assert.Single(analyzed);
        limiter.Set(ProcessingLimitState.FullSpeed);
        await SwitchAsync(Family);
        await session.Current!.Jobs.UntilStateAsync(job, ProcessingJobState.Completed);

        Assert.Equal(["0", "1"], analyzed.Order());
    }

    [Fact]
    public async Task Switch_WithAPausedMetadataImport_ReportsItWaiting_AndResumeRunsIt()
    {
        var handler = new TestStageHandler(PackageImportJobs.Stage, ResourcePool.Io);
        Start(handler);
        await SwitchAsync(Family);
        jobs.Current!.Pause();
        var job = await EnqueueAsync(PackageImportJobs.Job, PackageImportJobs.Stage, imports.Register("photos.mfcpack").ToString());
        Assert.NotNull(await WaitingImportAsync());

        await SwitchAsync(Archive);
        Assert.Null(await WaitingImportAsync());
        await SwitchAsync(Family);
        var waiting = await WaitingImportAsync();
        Assert.Empty(handler.Started);
        jobs.Current!.Resume();
        await session.Current!.Jobs.UntilStateAsync(job, ProcessingJobState.Completed);

        Assert.Equal(new WaitingMetadataImport(job, "photos.mfcpack", IsJobPaused: false), waiting);
        Assert.Null(await WaitingImportAsync());
    }

    [Fact]
    public async Task WaitingImport_FromAnEarlierAppRun_IsNotReported()
    {
        Start(new TestStageHandler(PackageImportJobs.Stage, ResourcePool.Io));
        await SwitchAsync(Family);
        jobs.Current!.Pause();
        await EnqueueAsync(PackageImportJobs.Job, PackageImportJobs.Stage, Guid.NewGuid().ToString());

        Assert.Null(await WaitingImportAsync());
    }

    [Fact]
    public async Task WaitingImport_PausedByItself_SaysSo()
    {
        Start(new TestStageHandler(PackageImportJobs.Stage, ResourcePool.Io, (_, token) => TestWait.NeverAsync(token)));
        await SwitchAsync(Family);
        var job = await EnqueueAsync(PackageImportJobs.Job, PackageImportJobs.Stage, imports.Register("photos.mfcpack").ToString());
        Assert.Null(await WaitingImportAsync());

        await PumpAsync(jobs.Current!.PauseJobAsync(job, Token));

        Assert.Equal(new WaitingMetadataImport(job, "photos.mfcpack", IsJobPaused: true), await WaitingImportAsync());
    }

    [Fact]
    public async Task Switch_ToALibraryThatCantBeOpened_KeepsTheOldOneWorking()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Start(new TestStageHandler("import", ResourcePool.Io, async (_, token) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(token);
        }));
        await SwitchAsync(Family);
        var job = await EnqueueAsync("import", 3);
        using var backup = work.Begin(session.Current!, LibraryWorkKind.Backup, Token);
        await started.Task.WaitAsync(TestWait.DefaultTimeout, Token);
        var old = session.Current;
        var scheduler = jobs.Current;

        // Another app has it.
        await archive.OpenAgainAsync();
        var error = await Assert.ThrowsAsync<LibraryOpenException>(() => SwitchAsync(Archive));

        Assert.Equal(LibraryOpenError.InUse, error.Error);
        Assert.Same(old, session.Current);
        Assert.Same(scheduler, jobs.Current);
        Assert.False(backup.Token.IsCancellationRequested);
        release.SetResult();
        await session.Current!.Jobs.UntilStateAsync(job, ProcessingJobState.Completed);
    }

    [Fact]
    public async Task Switch_ToALibraryWhoseJobsCantStart_OpensTheOldOneAgain_AndItsWorkGoesOn()
    {
        var hold = true;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Start(new TestStageHandler("import", ResourcePool.Io, async (_, token) =>
        {
            started.TrySetResult();
            if (Volatile.Read(ref hold))
            {
                await TestWait.NeverAsync(token);
            }
        }));
        await SwitchAsync(Family);
        var job = await EnqueueAsync("import", 2);
        await started.Task.WaitAsync(TestWait.DefaultTimeout, Token);
        failStartOf = Archive;
        Volatile.Write(ref hold, false);

        var error = await Assert.ThrowsAsync<LibraryOpenException>(() => SwitchAsync(Archive));

        Assert.Equal(LibraryOpenError.NotWritable, error.Error);
        Assert.Equal(Family, session.Current!.Layout.RootDirectory);
        await session.Current.Jobs.UntilStateAsync(job, ProcessingJobState.Completed);

        // The failed library was closed.
        await archive.OpenAgainAsync();
    }

    [Fact]
    public async Task Switch_QuicklyBackAndForth_EndsInTheLastLibrary_WithNothingLost()
    {
        var done = new ConcurrentQueue<string>();
        Start(new TestStageHandler("import", ResourcePool.Io, async (context, token) =>
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            done.Enqueue(context.WorkItem.Payload!);
        }));
        await SwitchAsync(Family);
        var job = await EnqueueAsync("import", 60);

        await PumpAsync(Task.WhenAll(
            OpenAsync(Archive), OpenAsync(Family), OpenAsync(Archive), OpenAsync(Archive), OpenAsync(Family)));

        Assert.Equal(Family, session.Current!.Layout.RootDirectory);
        Assert.Same(session.Current, jobs.Current!.Library);
        await session.Current.Jobs.UntilStateAsync(job, ProcessingJobState.Completed);
        Assert.Equal(60, done.Distinct().Count());
        await archive.OpenAgainAsync();
    }

    [Fact]
    public async Task Switch_DuringAnExport_CancelsItForGood_AndDoesntCountIt()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TestStageHandler(PackageExportJobs.Stage, ResourcePool.Io, async (_, token) =>
        {
            started.TrySetResult();
            await TestWait.NeverAsync(token);
        });
        Start(handler);
        await SwitchAsync(Family);
        var request = exports.Register(new PackageExportRequest(new LibraryPackageOptions(), "family.mfcpack"));
        var job = await EnqueueAsync(PackageExportJobs.Job, PackageExportJobs.Stage, request.ToString());
        await started.Task.WaitAsync(TestWait.DefaultTimeout, Token);

        var status = await switcher.GetStatusAsync(Token);
        var toArchive = await SwitchAsync(Archive);
        await SwitchAsync(Family);

        Assert.Equal([LibraryWorkKind.MetadataExport], status!.LostWork);
        Assert.Equal(0, status.ContinuingItems);
        Assert.Equal(0, toArchive.Left!.ContinuingItems);
        Assert.Equal(ProcessingJobState.Cancelled, (await session.Current!.Jobs.GetJobAsync(job, Token))!.State);
        Assert.Single(handler.Started);
    }

    [Fact]
    public async Task Switch_WithAnExportBehindAMergeThatHoldsTheWriter_StopsTheMerge()
    {
        // A merge is one long write; cancelling the export is a write too, so it's queued behind it.
        var item = family.NewItem(1);
        var aborted = false;
        using var hangGuard = new CancellationTokenSource(TestWait.DefaultTimeout / 2);
        var merging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var merge = new TestStageHandler("merge", ResourcePool.Io, async (context, token) =>
        {
            await context.Library.Items.AddRangeAsync([item], CancellationToken.None);
            await context.Library.Metadata.UpdateManyAsync(
                [item.Id],
                _ =>
                {
                    merging.TrySetResult();
                    WaitHandle.WaitAny([token.WaitHandle, hangGuard.Token.WaitHandle], TestWait.DefaultTimeout);
                    aborted = token.IsCancellationRequested;
                    token.ThrowIfCancellationRequested();
                    return false;
                },
                cancellationToken: CancellationToken.None);
        });
        Start(merge, new TestStageHandler(PackageExportJobs.Stage, ResourcePool.Io, (_, token) => TestWait.NeverAsync(token)));
        await SwitchAsync(Family);
        var export = exports.Register(new PackageExportRequest(new LibraryPackageOptions(), "family.mfcpack"));
        var job = await EnqueueAsync(PackageExportJobs.Job, PackageExportJobs.Stage, export.ToString());
        await EnqueueAsync("merge", 1);
        await merging.Task.WaitAsync(TestWait.DefaultTimeout, Token);

        await SwitchAsync(Archive);

        Assert.Equal(Archive, session.Current!.Layout.RootDirectory);
        Assert.True(aborted);
        var state = await ReadClosedAsync(family, async library => (await library.Jobs.GetJobAsync(job, Token))!.State);
        Assert.Equal(ProcessingJobState.Cancelled, state);
    }

    [Fact]
    public async Task Switch_WithAnExportAndWorkThatEndsLate_DoesntStartTheExportAgain()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TestStageHandler(PackageExportJobs.Stage, ResourcePool.Io, async (_, token) =>
        {
            started.TrySetResult();
            await TestWait.NeverAsync(token);
        });
        Start(handler);
        await SwitchAsync(Family);
        var library = session.Current!;
        var export = exports.Register(new PackageExportRequest(new LibraryPackageOptions(), "family.mfcpack"));
        var job = await EnqueueAsync(PackageExportJobs.Job, PackageExportJobs.Stage, export.ToString());
        await started.Task.WaitAsync(TestWait.DefaultTimeout, Token);
        var backup = work.Begin(library, LibraryWorkKind.Backup, Token);

        // The backup ends only while the jobs are being stopped because of it.
        var switching = OpenAsync(Archive);
        await TestWait.UntilAsync(() => backup.Token.IsCancellationRequested, () => "the backup wasn't stopped");
        await TestWait.UntilAsync(
            () =>
            {
                if (jobs.Current is not null)
                {
                    clock.Advance(JobScheduler.StopGracePeriod);
                }

                return jobs.Current is null;
            },
            () => "the jobs weren't stopped");

        // The export doesn't wait for the backup.
        await library.Jobs.UntilStateAsync(job, ProcessingJobState.Cancelled);
        backup.Dispose();
        await PumpAsync(switching);
        var states = await ReadClosedAsync(family, async closed => (await closed.Jobs.GetWorkItemsAsync(job, Token)).Select(item => item.State).ToList());

        Assert.Equal([WorkItemState.Cancelled], states);
    }

    [Fact]
    public async Task Switch_WaitsForStoppedWorkToEnd_BeforeTheLibraryCloses()
    {
        Start();
        await SwitchAsync(Family);
        var library = session.Current!;
        var backup = work.Begin(library, LibraryWorkKind.Backup, Token);

        var switching = SwitchAsync(Archive);
        await TestWait.UntilAsync(() => backup.Token.IsCancellationRequested, () => "the backup wasn't stopped");
        Assert.False(switching.IsCompleted);
        Assert.Same(library, session.Current);

        // What it still does before it ends reaches the library.
        await library.Items.AddRangeAsync([family.NewItem(7)], Token);
        backup.Dispose();
        await switching;

        Assert.Equal(1, await ReadClosedAsync(family, async closed => await closed.Items.CountAsync(MediaItemFilter.All, Token)));
    }

    [Fact]
    public async Task ReadIdentity_WorksForAnOpenAndAClosedLibrary_AndLeavesTheFolderAsItWas()
    {
        Start();
        await SwitchAsync(Family);
        var expected = new LibraryIdentity(session.Current!.Library.Id, session.Current.Library.Name);
        Assert.Equal(expected, await family.Store.ReadIdentityAsync(Family, Token));
        await SwitchAsync(Archive);
        var before = Directory.GetFiles(Family).Order().ToList();

        Assert.Equal(expected, await family.Store.ReadIdentityAsync(Family, Token));

        Assert.Equal(before, Directory.GetFiles(Family).Order());
    }

    [Fact]
    public async Task ReadIdentity_WithSpecialCharactersInThePath_Works()
    {
        await using var library = await family.Store.CreateAsync(Family, "Räume #1 100% & more", Token);
        var expected = new LibraryIdentity(library.Library.Id, "Räume #1 100% & more");
        await library.DisposeAsync();

        Assert.Equal(expected, await family.Store.ReadIdentityAsync(library.Layout.RootDirectory, Token));
    }

    [Theory]
    [InlineData(null, LibraryOpenError.NotFound)]
    [InlineData("not a database, only text that is long enough to be read as a header", LibraryOpenError.NotALibrary)]
    [InlineData("", LibraryOpenError.NotALibrary)]
    public async Task ReadIdentity_OfAnotherFolder_SaysWhy(string? content, LibraryOpenError expected)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Family, "other #1 100%.mfc")).FullName;
        if (content is not null)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, LibraryLayout.DatabaseFileName), content, Token);
        }

        var error = await Assert.ThrowsAsync<LibraryOpenException>(() => family.Store.ReadIdentityAsync(folder, Token));

        Assert.Equal(expected, error.Error);
    }

    private void Start(params IStageHandler[] handlers) => Start(null, handlers);

    private void Start(IProcessingLimiter? limiter, params IStageHandler[] handlers)
    {
        var settings = new InMemorySettingsStore();
        jobs = new JobSystem(handlers, () => settings, new ProcessingSettings(2), new JobProgressTracker(clock), clock, NullLogger<JobSystem>.Instance, limiter: limiter);
        var failing = new FailingStart(jobs, library => library.Layout.RootDirectory == failStartOf);
        session = new LibrarySession(failing);
        switcher = new LibrarySwitcher(session, family.Store, work, exports, clock, NullLogger<LibrarySwitcher>.Instance, failing);
    }

    private Task<LibrarySwitch> OpenAsync(string directory) =>
        switcher.SwitchAsync(directory, token => family.Store.OpenAsync(directory, token), Token);

    private Task<LibrarySwitch> SwitchAsync(string directory) => PumpAsync(OpenAsync(directory));

    // The scheduler gives running work a grace period by the clock: let it pass until the call ends.
    private async Task<T> PumpAsync<T>(Task<T> task)
    {
        await TestWait.UntilAsync(
            () =>
            {
                clock.Advance(JobScheduler.StopGracePeriod);
                return task.IsCompleted;
            },
            () => "the call didn't end");
        return await task;
    }

    private Task<Id<ProcessingJob>> EnqueueAsync(string stage, int count) =>
        EnqueueAsync(stage, stage, [.. Enumerable.Range(0, count).Select(i => i.ToString(CultureInfo.InvariantCulture))]);

    private Task<Id<ProcessingJob>> EnqueueAsync(string type, string stage, params string[] payloads) =>
        jobs.Current!.EnqueueJobAsync(
            new JobRequest(type, type, JobPriority.Import, [.. payloads.Select(payload => new WorkItemRequest(stage, Payload: payload))]), Token);

    private Task<WaitingMetadataImport?> WaitingImportAsync() =>
        new GetWaitingMetadataImportQueryHandler(imports, jobs).Handle(new GetWaitingMetadataImportQuery(), Token);

    private static async Task<T> ReadClosedAsync<T>(LibraryTestBed bed, Func<IOpenLibrary, Task<T>> read)
    {
        await using var library = await bed.Store.OpenAsync(bed.Temporary.LibraryDirectory, Token);
        return await read(library);
    }

    private sealed class FailingStart(JobSystem inner, Func<IOpenLibrary, bool> fails) : IJobSystem
    {
        public IJobScheduler? Current => inner.Current;

        public Task<IJobScheduler> StartAsync(IOpenLibrary library, CancellationToken cancellationToken = default) =>
            fails(library) ? Task.FromException<IJobScheduler>(new IOException("The drive is gone.")) : inner.StartAsync(library, cancellationToken);

        public Task StopAsync() => inner.StopAsync();

        public Task<int> CountPendingAsync(CancellationToken cancellationToken = default) => inner.CountPendingAsync(cancellationToken);
    }
}
