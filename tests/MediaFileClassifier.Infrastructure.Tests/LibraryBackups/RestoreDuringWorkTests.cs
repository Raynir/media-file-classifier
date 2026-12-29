using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Jobs;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Infrastructure.Tests.LibraryPackages;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryBackups;

/// <summary>
/// Restoring while the library is in use, and while another one is opened (MFC-365). The library is closed by the library
/// switcher, as for a switch.
/// </summary>
[Collection(PackageResolveLockCollection.Name)]
public sealed class RestoreDuringWorkTests : IAsyncLifetime
{
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private RestoreTestBed bed = null!;
    private TestStageHandler work = null!;
    private TestStageHandler export = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        work = new TestStageHandler("work", ResourcePool.Io, RunUntilStoppedAsync);
        export = new TestStageHandler(PackageExportJobs.Stage, ResourcePool.Io, RunUntilStoppedAsync);
        bed = await RestoreTestBed.CreateAsync(work, export, new TestStageHandler(PackageImportJobs.Stage, ResourcePool.Io, RunUntilStoppedAsync));
    }

    public async ValueTask DisposeAsync() => await PumpAsync(bed.DisposeAsync().AsTask());

    // An import of files and an analysis are both jobs to the switcher.
    [Fact]
    public async Task Restore_DuringAJob_StopsIt_AndUndoLetsItGoOn()
    {
        var backup = await bed.BackUpAsync();
        var job = await EnqueueAsync("work", "work");
        await started.Task.WaitAsync(TestWait.DefaultTimeout, Token);

        var restored = await PumpAsync(bed.RestoreAsync(backup));

        Assert.True(restored.Succeeded);
        Assert.Equal(RestoreTestBed.Before, await bed.DescribeAsync());
        Assert.Null(await bed.Session.Current!.Jobs.GetJobAsync(job, Token));

        Assert.True((await PumpAsync(bed.SendAsync(new UndoLibraryRestoreCommand(restored.Kept!.Id), Token))).Succeeded);
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
        await TestWait.UntilAsync(() => work.Started.Count == 2, () => "the job didn't go on");
    }

    [Fact]
    public async Task Restore_DuringAMetadataExport_CancelsIt()
    {
        var backup = await bed.BackUpAsync();
        var request = bed.Exports.Register(new PackageExportRequest(new LibraryPackageOptions(), "test.mfcpack"));
        var job = await EnqueueAsync(PackageExportJobs.Job, PackageExportJobs.Stage, request.ToString());
        await started.Task.WaitAsync(TestWait.DefaultTimeout, Token);

        var restored = await PumpAsync(bed.RestoreAsync(backup));

        Assert.True(restored.Succeeded);
        Assert.True((await PumpAsync(bed.SendAsync(new UndoLibraryRestoreCommand(restored.Kept!.Id), Token))).Succeeded);
        Assert.Equal(ProcessingJobState.Cancelled, (await bed.Session.Current!.Jobs.GetJobAsync(job, Token))!.State);
        Assert.Single(export.Started);
    }

    [Fact]
    public async Task Restore_DuringAMetadataImport_IsRefused()
    {
        var backup = await bed.BackUpAsync();
        await EnqueueAsync(PackageImportJobs.Job, PackageImportJobs.Stage);
        await started.Task.WaitAsync(TestWait.DefaultTimeout, Token);
        var open = bed.Session.Current;

        Assert.Equal(RestoreFromBackupFailure.ImportRunning, (await bed.RestoreAsync(backup)).Failure);

        Assert.Same(open, bed.Session.Current);
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
        Assert.Empty(bed.BackupFolderNames());
    }

    [Fact]
    public async Task Restore_DuringABackup_StopsItFirst_AndLeavesNoHalfFile()
    {
        var backup = await bed.BackUpAsync();
        using var closing = new ManualResetEventSlim();
        var folder = bed.Temporary.Combine("running");
        var running = bed.SendAsync(
            new BackUpLibraryCommand(folder, Progress: new Blocking(() =>
            {
                started.TrySetResult();
                closing.Wait(TestWait.DefaultTimeout);
            })),
            Token);
        await StartedBeforeEndAsync(running, result => result.Failure?.ToString() ?? "it succeeded");

        var restored = await PumpAsync(bed.RestoreAsync(backup, step =>
        {
            if (step.Stage == RestoreLibraryStage.Closing)
            {
                closing.Set();
            }
        }));

        Assert.True(restored.Succeeded);
        Assert.Equal(RestoreTestBed.Before, await bed.DescribeAsync());
        Assert.True(running.IsCompleted);
        await Record.ExceptionAsync(() => running);
        var files = Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
        Assert.Equal(running.IsCompletedSuccessfully ? 1 : 0, files.Length);
    }

    [Fact]
    public async Task Restore_WhileAnotherOneRuns_IsRefused()
    {
        var backup = await bed.BackUpAsync();
        Task<RestoreFromBackupResult>? second = null;

        var first = await PumpAsync(bed.RestoreAsync(backup, _ => second ??= bed.RestoreAsync(backup)));

        Assert.True(first.Succeeded);
        Assert.Equal(RestoreFromBackupFailure.Busy, (await second!).Failure);
        Assert.Equal(RestoreTestBed.Before, await bed.DescribeAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_AnotherLibraryOpenedBeforeTheReopen_StaysOpen(bool replacingFails)
    {
        var backup = await bed.BackUpAsync();
        await using var other = await LibraryTestBed.CreateAsync();
        await other.Library.DisposeAsync();
        bed.Files.BeforeStep = () =>
        {
            if (replacingFails)
            {
                throw new IOException("The drive is gone.");
            }
        };
        bed.BeforeOpen = async () =>
        {
            bed.BeforeOpen = () => Task.CompletedTask;
            Assert.True((await bed.SendAsync(new OpenLibraryCommand(other.Temporary.LibraryDirectory), Token)).Succeeded);
        };

        var result = await PumpAsync(bed.RestoreAsync(backup));

        var open = bed.Session.Current!;
        Assert.Equal(other.Temporary.LibraryDirectory, open.Layout.RootDirectory);
        Assert.Equal(!replacingFails, result.OtherIsOpen);
        Assert.Equal(replacingFails ? RestoreFromBackupFailure.NotReplaced : null, result.Failure);

        bed.Files.BeforeStep = null;
        Assert.True((await PumpAsync(bed.SendAsync(new OpenLibraryCommand(bed.Layout.RootDirectory), Token))).Succeeded);
        Assert.Equal(replacingFails ? RestoreTestBed.After : RestoreTestBed.Before, await bed.DescribeAsync());
        if (!replacingFails)
        {
            Assert.True((await PumpAsync(bed.SendAsync(new UndoLibraryRestoreCommand(result.Kept!.Id), Token))).Succeeded);
            Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
        }
    }

    [Fact]
    public async Task Restore_AnotherLibraryOpenedWhileUnpacking_ReplacesNothing()
    {
        var backup = await bed.BackUpAsync();
        await using var other = await LibraryTestBed.CreateAsync();
        await other.Library.DisposeAsync();
        using var opened = new ManualResetEventSlim();
        var restoring = Task.Run(
            () => bed.RestoreAsync(backup, step =>
            {
                if (step.Fraction > 0)
                {
                    started.TrySetResult();
                    opened.Wait(TestWait.DefaultTimeout);
                }
            }),
            Token);
        await StartedBeforeEndAsync(restoring, result => result.Failure?.ToString() ?? "it succeeded");
        await PumpAsync(bed.SendAsync(new OpenLibraryCommand(other.Temporary.LibraryDirectory), Token));
        opened.Set();

        Assert.Equal(RestoreFromBackupFailure.NoLibrary, (await PumpAsync(restoring)).Failure);

        Assert.Equal(other.Temporary.LibraryDirectory, bed.Session.Current!.Layout.RootDirectory);
        Assert.Empty(bed.BackupFolderNames());
        await PumpAsync(bed.SendAsync(new OpenLibraryCommand(bed.Layout.RootDirectory), Token));
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
    }

    private async Task RunUntilStoppedAsync(WorkItemContext context, CancellationToken token)
    {
        started.TrySetResult();
        await TestWait.NeverAsync(token);
    }

    // Waits for the call to get to its gate. One that ends first fails the test at once, with its own exception or
    // result and the error it logged.
    private async Task StartedBeforeEndAsync<T>(Task<T> call, Func<T, string> outcome)
    {
        await Task.WhenAny(started.Task, call).WaitAsync(TestWait.DefaultTimeout, Token);
        if (!started.Task.IsCompleted)
        {
            var result = await call;
            var errors = string.Join(Environment.NewLine, bed.Logged.Errors.Select(error => error.Exception));
            Assert.Fail($"The call ended before it got to its gate: {outcome(result)}{Environment.NewLine}{errors}");
        }
    }

    private Task<Domain.Identity.Id<ProcessingJob>> EnqueueAsync(string type, string stage, string? payload = null) =>
        bed.Jobs.Current!.EnqueueJobAsync(new JobRequest(type, type, JobPriority.Import, [new WorkItemRequest(stage, Payload: payload)]), Token);

    private Task PumpAsync(Task task) => PumpAsync(task.ContinueWith(
        ended =>
        {
            ended.GetAwaiter().GetResult();
            return true;
        },
        TaskScheduler.Default));

    // The scheduler gives running work a grace period by the clock: let it pass until the call ends.
    private async Task<T> PumpAsync<T>(Task<T> task)
    {
        await TestWait.UntilAsync(
            () =>
            {
                bed.Bed.Clock.Advance(JobScheduler.StopGracePeriod);
                return task.IsCompleted;
            },
            () => "the call didn't end");
        return await task;
    }

    private sealed class Blocking(Action block) : IProgress<LibraryBackupProgress>
    {
        public void Report(LibraryBackupProgress value) => block();
    }
}
