using System.Diagnostics;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Matching;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Matching;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Jobs;
using MediaFileClassifier.Testing.AI;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediaFileClassifier.UseCases.Libraries.CreateLibraryBackup;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Tags.Operations;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// Tests for <see cref="ImportPackageStage"/> on the import test set: real package, reader, matcher, merger, report
/// store, backup and scheduler.
/// </summary>
[Collection(PackageResolveLockCollection.Name)]
public sealed partial class ImportPackageStageTests : IAsyncLifetime
{
    private readonly PackageImports imports = new();
    private readonly FakePublisher publisher = new();
    private readonly StubAvailability availability = new();
    private readonly List<IAiProvider> providers = [];
    private ImportTestSet set = null!;
    private BackupSender sender = null!;
    private JobScheduler scheduler = null!;

    private readonly Killing killing = new();
    private readonly TagOperationQueue tagOperations = new(new ManualClock(), NullLogger<TagOperationQueue>.Instance);
    private bool reopened;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IOpenLibrary Library => set.Target.Library;

    private LibraryLayout Layout => Library.Layout;

    public async ValueTask InitializeAsync()
    {
        set = await ImportTestSet.CreateAsync();
        sender = new BackupSender(set.Target);
        scheduler = CreateScheduler();
    }

    public async ValueTask DisposeAsync()
    {
        if (!reopened)
        {
            await scheduler.DisposeAsync();
        }

        tagOperations.Dispose();
        await set.DisposeAsync();
    }

    [Fact]
    public async Task Handle_WaitsForARunningTagOperation_AndHoldsOffTheNextOne()
    {
        var held = await tagOperations.HoldAsync(Token);
        var import = RunAsync();
        await TestWait.UntilAsync(() => imports.Progress is not null, () => "the import to start");
        Assert.Equal(PackageImportStage.Backup, imports.Progress!.Stage);
        Assert.Empty(Directory.Exists(Layout.BackupsDirectory) ? Directory.GetFiles(Layout.BackupsDirectory) : []);

        Task<IDisposable>? next = null;
        var ranDuringTheMerge = true;
        OnceInTheMerge(() =>
        {
            next = tagOperations.HoldAsync(Token);
            ranDuringTheMerge = next.IsCompleted;
        });
        held.Dispose();
        await import;

        Assert.True(imports.LastOutcome!.Succeeded, imports.LastOutcome.Error);
        Assert.False(ranDuringTheMerge);
        (await next!).Dispose();
    }

    [Fact]
    public async Task Handle_RealPackage_MergesAndStoresAReportThatSurvivesReopening()
    {
        await FavoriteInPackageAsync("album/beach.jpg");
        foreach (var tag in new[] { "sea", "sand" })
        {
            await ExecuteAsync(
                set.PackagePath,
                "INSERT INTO tag_assignments (item_id, tag, source, run_id, other_form_derived, created_at) "
                + FormattableString.Invariant($"SELECT id, '{tag}', 'User', NULL, 0, '2026-11-01T00:00:00.0000000Z' FROM items WHERE path = 'album/beach.jpg'"));
        }

        var before = await File.ReadAllBytesAsync(set.PackagePath, Token);
        var stages = new List<PackageImportStage>();
        var held = new List<bool>();
        imports.Changed += (_, _) =>
        {
            if (imports.Progress is { } progress)
            {
                stages.Add(progress.Stage);
                held.Add(scheduler.IsPoolHeld(ResourcePool.Ai));
            }
        };

        await RunAsync();

        var outcome = imports.LastOutcome!;
        Assert.True(outcome.Succeeded, outcome.Error);
        Assert.Equal(Enum.GetValues<PackageImportStage>(), stages.Distinct());
        Assert.All(stages.Zip(held).Where(entry => entry.First > PackageImportStage.Backup), entry => Assert.True(entry.Second));
        Assert.False(scheduler.IsPoolHeld(ResourcePool.Ai));
        Assert.Null(imports.Progress);
        var beach = await Library.Items.GetAsync(set.TargetItems["beach"].Id, Token);
        Assert.True(beach!.IsFavorite);
        Assert.Equal(before, await File.ReadAllBytesAsync(set.PackagePath, Token));
        Assert.Equal(before, await File.ReadAllBytesAsync(Layout.ImportedPackagePath, Token));
        Assert.False(File.Exists(Layout.PartialImportedPackagePath));
        var published = Assert.Single(publisher.Of<ItemsMetadataChanged>());
        Assert.Contains(beach.Id, published.ItemIds);
        Assert.True(published.Change.HasFlag(ItemMetadataChange.Favorite));

        await scheduler.DisposeAsync();
        reopened = true;
        await set.Target.ReopenAsync();
        var overview = await Library.ImportReport.GetAsync(Token);

        Assert.Equal(outcome.Result!.ImportId, overview!.Import.Id);
        Assert.Equal(Path.GetFileName(set.PackagePath), overview.Import.PackageName);
        Assert.Equal(before.Length, overview.Import.PackageSize);
        Assert.Equal(17, overview.ItemCount);
        Assert.Equal((7, 4, 5, 1), (overview.MatchedCount, overview.NeedsReviewCount, overview.UnmatchedCount, overview.UnknownTypeCount));
        Assert.Equal((7, 4, 5), (outcome.Result.MatchedCount, outcome.Result.NeedsReviewCount, outcome.Result.UnmatchedCount));
        Assert.True(File.Exists(Path.Combine(Layout.BackupsDirectory, overview.Import.BackupFileName!)));
        var entry = Assert.Single(await Library.ImportReport.GetItemsAsync([set.SourceIds["Photos:album/beach.jpg"]], Token));
        Assert.Equal("Photos", entry.Item.FolderLabel);
        Assert.True(Assert.Single(entry.Matches).Changes.HasFlag(PackageItemChangeKinds.Favorite));
        var twice = Assert.Single(await Library.ImportReport.GetItemsAsync([set.SourceIds["Photos:album/dup.jpg"]], Token));
        Assert.Equal([0, 1], twice.Matches.Select(match => match.Rank));

        // The import is one entry of the edit history, and what came into an item without values is one line in it.
        var logged = Assert.Single(await Library.MetadataHistory.GetOperationsAsync([MetadataOperationKind.Import], 0, 10, Token));
        Assert.Equal(1, logged.ItemCount);
        Assert.NotNull(logged.JobId);
        await using var db = await new LibraryConnectionFactory(Layout.DatabasePath).CreateContextAsync(cancellationToken: Token);
        Assert.Equal((beach.Id, MetadataKey.FirstValues), Assert.Single(db.MetadataLogChanges.AsEnumerable().Select(change => (change.ItemId, change.Key))));
    }

    [Fact]
    public async Task Handle_SecondImport_ReplacesTheReportAndDeletesThePreviousBackup()
    {
        await RunAsync();
        var first = (await Library.ImportReport.GetAsync(Token))!.Import;
        sender.Tick();

        await RunAsync();

        var second = (await Library.ImportReport.GetAsync(Token))!.Import;
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal([second.BackupFileName], Backups());
    }

    [Theory]
    [InlineData(PackageImportStage.Matching)]
    [InlineData(PackageImportStage.Finishing)]
    public async Task Handle_KilledImport_KeepsItsBackupUntilTheNextSuccessfulImportDeletesIt(PackageImportStage killedAt)
    {
        await KillAsync(killedAt);
        var killed = Assert.Single(Backups());
        Assert.Equal([killed], Pending());

        sender.Tick();
        await RunAsync();

        var report = (await Library.ImportReport.GetAsync(Token))!.Import;
        Assert.Equal([report.BackupFileName], Backups());
        Assert.NotEqual(killed, report.BackupFileName);
        Assert.Empty(Pending());
        Assert.False(File.Exists(Layout.PendingImportBackupsPath));
    }

    [Fact]
    public async Task Handle_TwoKilledImportsInARow_BothBackupsAreDeletedByTheNextSuccessfulImport()
    {
        await KillAsync(PackageImportStage.Matching);
        sender.Tick();
        await KillAsync(PackageImportStage.Finishing);
        Assert.Equal(2, Pending().Count);
        Assert.Equal(2, Backups().Count);

        sender.Tick();
        await RunAsync();

        var report = (await Library.ImportReport.GetAsync(Token))!.Import;
        Assert.Equal([report.BackupFileName], Backups());
        Assert.False(File.Exists(Layout.PendingImportBackupsPath));
    }

    [Fact]
    public async Task Handle_ReportNotStored_KeepsTheBackupOnTheRecordUntilTheNextSuccessfulImport()
    {
        await ExecuteAsync("CREATE TRIGGER fail_report BEFORE INSERT ON package_import BEGIN SELECT RAISE(ABORT, 'Simulated failure.'); END");
        await Assert.ThrowsAsync<PackageImportException>(() => RunAsync());
        var kept = Path.GetFileName(imports.LastOutcome!.BackupPath);
        Assert.Equal([kept], Pending());

        await ExecuteAsync("DROP TRIGGER fail_report");
        sender.Tick();
        await RunAsync();

        Assert.False(File.Exists(Path.Combine(Layout.BackupsDirectory, kept!)));
        Assert.Single(Backups());
        Assert.Empty(Pending());
    }

    [Fact]
    public async Task Handle_CleanEnds_LeaveNothingOnTheRecord()
    {
        await RunAsync();
        Assert.False(File.Exists(Layout.PendingImportBackupsPath));
        await FavoriteInPackageAsync("album/beach.jpg");
        await ExecuteAsync("CREATE TRIGGER fail_merge BEFORE UPDATE ON media_item BEGIN SELECT RAISE(ABORT, 'Simulated failure.'); END");
        sender.Tick();

        await Assert.ThrowsAsync<PackageImportException>(() => RunAsync());

        Assert.False(File.Exists(Layout.PendingImportBackupsPath));
    }

    [Fact]
    public async Task Handle_FailedOrCancelledImportAfterAKilledOne_KeepsTheOldBackups()
    {
        await KillAsync(PackageImportStage.Finishing);
        var killed = Pending();
        await FavoriteInPackageAsync("album/beach.jpg");
        await ExecuteAsync("CREATE TRIGGER fail_merge BEFORE UPDATE ON media_item BEGIN SELECT RAISE(ABORT, 'Simulated failure.'); END");
        sender.Tick();
        await Assert.ThrowsAsync<PackageImportException>(() => RunAsync());
        await ExecuteAsync("DROP TRIGGER fail_merge");
        sender.Tick();
        using var cancel = new CancellationTokenSource();
        imports.Changed += (_, _) =>
        {
            if (imports.Progress?.Stage == PackageImportStage.Matching)
            {
                cancel.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HandleAsync(imports.Register(set.PackagePath), cancel.Token));

        Assert.Equal(killed, Pending());
        Assert.Equal(killed.Count, Backups().Count);
    }

    [Fact]
    public async Task Handle_DamagedOrForgedRecord_DeletesOnlyBackupsAndFailsNothing()
    {
        Directory.CreateDirectory(Layout.BackupsDirectory);
        var outside = Path.Combine(Layout.RootDirectory, "keep.txt");
        await File.WriteAllTextAsync(outside, "x", Token);
        var notABackup = Path.Combine(Layout.BackupsDirectory, "notes.txt");
        await File.WriteAllTextAsync(notABackup, "x", Token);
        var listed = "library-v1-20261001-100000-000.db";
        await File.WriteAllTextAsync(Path.Combine(Layout.BackupsDirectory, listed), "x", Token);
        Directory.CreateDirectory(Layout.ImportsDirectory);
        await File.WriteAllLinesAsync(
            Layout.PendingImportBackupsPath,
            ["..\\keep.txt", "../keep.txt", outside, "notes.txt", "\0\u0001??", string.Empty, "  " + listed + "  ", "library-v1-20261001-100000-000.db\\..\\..\\keep.txt"],
            Token);

        await RunAsync();

        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(notABackup));
        Assert.False(File.Exists(Path.Combine(Layout.BackupsDirectory, listed)));
        Assert.False(File.Exists(Layout.PendingImportBackupsPath));
        Assert.True(imports.LastOutcome!.Succeeded);
    }

    [Fact]
    public async Task Handle_UnreadableRecord_DoesNotFailTheImport()
    {
        Directory.CreateDirectory(Layout.PendingImportBackupsPath);

        await RunAsync();

        Assert.True(imports.LastOutcome!.Succeeded);
    }

    [Theory]
    [InlineData(CreateLibraryBackupFailure.NotWritten, PackageImportFailure.BackupFailed, false)]
    [InlineData(CreateLibraryBackupFailure.NoSpace, PackageImportFailure.BackupNoSpace, true)]
    [InlineData(CreateLibraryBackupFailure.NotWritable, PackageImportFailure.BackupNotWritable, false)]
    public async Task Handle_BackupFails_DoesNotStart(CreateLibraryBackupFailure reason, PackageImportFailure failure, bool namesTheDrive)
    {
        await RunAsync();
        var before = await SnapshotAsync();
        sender.Fails = true;
        sender.FailsWith = reason;

        await Assert.ThrowsAsync<PackageImportException>(() => RunAsync());

        Assert.Equal(failure, imports.LastOutcome!.Failure);
        Assert.Equal(namesTheDrive, imports.LastOutcome.BackupDrive is { Length: > 0 });
        Assert.False(imports.LastOutcome.LibraryChanged);
        await AssertUnchangedAsync(before);
    }

    [Theory]
    [InlineData(PackageImportStage.Backup)]
    [InlineData(PackageImportStage.Reading)]
    [InlineData(PackageImportStage.Matching)]
    [InlineData(PackageImportStage.Merging)]
    public async Task Handle_CancelledBeforeTheMergeIsSaved_LeavesEverythingAsItWas(PackageImportStage stage)
    {
        // Enough copies of one picture for the merge to report its progress in the middle.
        await Library.Items.AddRangeAsync(
            [.. Enumerable.Range(0, 250).Select(number => ImportTestSet.Item(set.TargetMedia.Id, $"Photos/many/{number}.jpg", 1002, content: 2))],
            Token);
        await RunAsync();
        await FavoriteInPackageAsync("album/beach.jpg");
        var before = await SnapshotAsync();
        using var cancel = new CancellationTokenSource();
        imports.Changed += (_, _) =>
        {
            if (imports.Progress is { } progress && progress.Stage == stage && (stage != PackageImportStage.Merging || progress.Done > 0))
            {
                cancel.Cancel();
            }
        };
        sender.Tick();
        var id = imports.Register(set.PackagePath);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HandleAsync(id, cancel.Token));

        Assert.True(cancel.IsCancellationRequested);
        Assert.NotNull(imports.Find(id));
        Assert.Null(imports.Progress);
        Assert.False((await Library.Items.GetAsync(set.TargetItems["beach"].Id, Token))!.IsFavorite);
        await AssertUnchangedAsync(before);
    }

    [Fact]
    public async Task Handle_CancelledAfterTheMergeIsSaved_StillStoresTheReport()
    {
        using var cancel = new CancellationTokenSource();
        imports.Changed += (_, _) =>
        {
            if (imports.Progress?.Stage == PackageImportStage.Finishing)
            {
                cancel.Cancel();
            }
        };

        await HandleAsync(imports.Register(set.PackagePath), cancel.Token);

        Assert.True(cancel.IsCancellationRequested);
        Assert.True(imports.LastOutcome!.Succeeded);
        Assert.NotNull(await Library.ImportReport.GetAsync(Token));
        Assert.True(File.Exists(Layout.ImportedPackagePath));
    }

    [Fact]
    public async Task CancelJob_WhileTheMergeRuns_StopsItAndLeavesEverythingAsItWas()
    {
        await RunAsync();
        await FavoriteInPackageAsync("album/beach.jpg");
        var before = await SnapshotAsync();
        sender.Tick();
        var stage = await StartWithStageAsync();
        Task<bool>? cancel = null;
        Id<ProcessingJob> jobId = default;
        OnceInTheMerge(() =>
        {
            cancel = Outside(() => scheduler.CancelJobAsync(jobId, Token));
            stage.WaitForCancel();
        });

        jobId = await EnqueueImportAsync();
        scheduler.Resume();
        await TestWait.UntilAsync(() => stage.Ended == 1, () => $"the import to end, {stage.Ended} did");

        Assert.True(await cancel!);
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Io) == 0, () => "no running work");
        Assert.Equal(ProcessingJobState.Cancelled, (await Library.Jobs.GetJobAsync(jobId, Token))!.State);
        Assert.Equal(WorkItemState.Cancelled, Assert.Single(await Library.Jobs.GetWorkItemsAsync(jobId, Token)).State);
        Assert.False((await Library.Items.GetAsync(set.TargetItems["beach"].Id, Token))!.IsFavorite);
        await AssertUnchangedAsync(before);
    }

    [Fact]
    public async Task PauseJob_WhileTheMergeRuns_StopsItAfterTheGrace_AndResumeImportsFromTheStart()
    {
        await RunAsync();
        await FavoriteInPackageAsync("album/beach.jpg");
        var before = await SnapshotAsync();
        sender.Tick();
        var stage = await StartWithStageAsync();
        Task<bool>? pause = null;
        Id<ProcessingJob> jobId = default;
        OnceInTheMerge(() =>
        {
            pause = Outside(() => scheduler.PauseJobAsync(jobId, Token));
            stage.WaitForCancel(() => set.Target.Clock.Advance(JobScheduler.StopGracePeriod));
        });

        jobId = await EnqueueImportAsync();
        scheduler.Resume();
        await TestWait.UntilAsync(() => stage.Ended == 1, () => $"the import to end, {stage.Ended} did");

        Assert.True(await pause!);
        await TestWait.UntilAsync(() => scheduler.GetRunningCount(ResourcePool.Io) == 0, () => "no running work");
        Assert.Equal(ProcessingJobState.Paused, (await Library.Jobs.GetJobAsync(jobId, Token))!.State);
        Assert.Equal(WorkItemState.Queued, Assert.Single(await Library.Jobs.GetWorkItemsAsync(jobId, Token)).State);
        Assert.False((await Library.Items.GetAsync(set.TargetItems["beach"].Id, Token))!.IsFavorite);
        await AssertUnchangedAsync(before);

        Assert.True(await scheduler.ResumeJobAsync(jobId, Token));
        await Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);
        Assert.True(imports.LastOutcome!.Succeeded);
        Assert.True((await Library.Items.GetAsync(set.TargetItems["beach"].Id, Token))!.IsFavorite);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelOrPauseJob_RightAfterTheMergeIsSaved_LeavesTheJobCompleted(bool pauses)
    {
        await FavoriteInPackageAsync("album/beach.jpg");
        await StartWithStageAsync();
        Task<bool>? stop = null;
        Id<ProcessingJob> jobId = default;
        imports.Changed += (_, _) =>
        {
            if (imports.Progress?.Stage == PackageImportStage.Finishing)
            {
                stop = Outside(() => pauses ? scheduler.PauseJobAsync(jobId, Token) : scheduler.CancelJobAsync(jobId, Token));
#pragma warning disable xUnit1031 // The stage waits here, so the stop is stored before the import ends.
                stop.Wait(Token);
#pragma warning restore xUnit1031
            }
        };

        jobId = await EnqueueImportAsync();
        scheduler.Resume();
        await Library.Jobs.UntilStateAsync(jobId, ProcessingJobState.Completed);

        Assert.Equal(pauses, await stop!);
        Assert.True(imports.LastOutcome!.Succeeded);
        Assert.NotNull(await Library.ImportReport.GetAsync(Token));
        Assert.True((await Library.Items.GetAsync(set.TargetItems["beach"].Id, Token))!.IsFavorite);
    }

    [Fact]
    public async Task Handle_MergeFails_LeavesEverythingAsItWas()
    {
        await RunAsync();
        await FavoriteInPackageAsync("album/beach.jpg");
        var before = await SnapshotAsync();
        await ExecuteAsync("CREATE TRIGGER fail_merge BEFORE UPDATE ON media_item BEGIN SELECT RAISE(ABORT, 'Simulated failure.'); END");
        sender.Tick();

        var failure = await Assert.ThrowsAsync<PackageImportException>(() => RunAsync());

        // No inner exception, which the job system could classify as transient and retry.
        Assert.Null(failure.InnerException);
        Assert.Equal(PackageImportFailure.Failed, imports.LastOutcome!.Failure);
        Assert.False(imports.LastOutcome.LibraryChanged);
        Assert.Null(imports.LastOutcome.BackupPath);
        await AssertUnchangedAsync(before);
    }

    [Fact]
    public async Task Handle_ReportCannotBeStored_KeepsTheBackupAndTellsTheLibraryChanged()
    {
        await FavoriteInPackageAsync("album/beach.jpg");
        await ExecuteAsync("CREATE TRIGGER fail_report BEFORE INSERT ON package_import BEGIN SELECT RAISE(ABORT, 'Simulated failure.'); END");

        await Assert.ThrowsAsync<PackageImportException>(() => RunAsync());

        var outcome = imports.LastOutcome!;
        Assert.Equal(PackageImportFailure.ReportNotStored, outcome.Failure);
        Assert.True(outcome.LibraryChanged);
        Assert.True(File.Exists(outcome.BackupPath));
        Assert.True((await Library.Items.GetAsync(set.TargetItems["beach"].Id, Token))!.IsFavorite);
        Assert.NotEmpty(publisher.Notifications);
        Assert.False(File.Exists(Layout.ImportedPackagePath));
        Assert.False(scheduler.IsPoolHeld(ResourcePool.Ai));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_PackageGoneOrReplacedSinceItWasChosen_FailsAsUnreadable(bool replaced)
    {
        var path = set.PackagePath;
        if (replaced)
        {
            await File.WriteAllTextAsync(path, "Not a package.", Token);
        }
        else
        {
            File.Delete(path);
        }

        await Assert.ThrowsAsync<PackageImportException>(() => RunAsync());

        Assert.Equal(PackageImportFailure.PackageUnreadable, imports.LastOutcome!.Failure);
        Assert.Equal(replaced ? LibraryPackageProblemKind.NotAPackage : null, imports.LastOutcome.Refusal?.Kind);
        Assert.Empty(Backups());
        Assert.False(File.Exists(Layout.PartialImportedPackagePath));
        Assert.False(scheduler.IsPoolHeld(ResourcePool.Ai));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_UserPausedAi_StaysPaused(bool duringTheImport)
    {
        if (duringTheImport)
        {
            imports.Changed += (_, _) =>
            {
                if (imports.Progress?.Stage == PackageImportStage.Matching)
                {
                    scheduler.PausePool(ResourcePool.Ai);
                }
            };
        }
        else
        {
            scheduler.PausePool(ResourcePool.Ai);
        }

        await RunAsync();

        Assert.True(imports.LastOutcome!.Succeeded);
        Assert.True(scheduler.IsPoolPaused(ResourcePool.Ai));
        Assert.False(scheduler.IsPoolHeld(ResourcePool.Ai));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Handle_ItemsWithoutEmbeddings_AreQueuedOnlyWithAnInstalledSearchModel(bool installed, int jobs)
    {
        providers.Add(new FakeEmbeddingProvider());
        availability.Installed = installed;

        await RunAsync();

        var queued = sender.Analyses;
        Assert.Equal(jobs, queued.Count);
        Assert.All(queued, command => Assert.Same(scheduler, command.Scheduler));
        Assert.All(queued, command => Assert.Equal([AnalyzerKeys.Embedding], command.Analyzers!));
        var summary = (await Library.ImportReport.GetAsync(Token))!.Import.Summary;
        Assert.Equal(queued.Sum(command => command.ItemIds.Count), summary.QueuedToEmbed);
        Assert.Equal(installed, summary.SearchModel is not null);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("0193d5c4-0000-7000-8000-000000000000")]
    public async Task Handle_RequestFromAnEarlierRun_FailsAsInterruptedAndRemovesTheUnfinishedCopy(string payload)
    {
        Directory.CreateDirectory(Layout.ImportsDirectory);
        await File.WriteAllTextAsync(Layout.PartialImportedPackagePath, "half", Token);

        var failure = await Assert.ThrowsAsync<PackageImportException>(() => HandleAsync(payload, Token));

        Assert.Contains("interrupted", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Layout.PartialImportedPackagePath));
        Assert.Empty(Backups());
    }

    private static async Task ExecuteAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // SQL written in this file.
        command.CommandText = sql;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(Token);
    }

    private Task ExecuteAsync(string sql) => ExecuteAsync(Layout.DatabasePath, sql);

    // Makes the item a favorite in the package, so the merge has something to change.
    private Task FavoriteInPackageAsync(string path) =>
        ExecuteAsync(set.PackagePath, FormattableString.Invariant($"UPDATE items SET is_favorite = 1, favorite_changed_at = '2026-11-01T00:00:00.0000000Z' WHERE path = '{path}'"));

    private Task RunAsync() => HandleAsync(imports.Register(set.PackagePath), Token);

    private Task HandleAsync(Guid id, CancellationToken cancellationToken) => HandleAsync(id.ToString(), cancellationToken);

    private Task HandleAsync(string payload, CancellationToken cancellationToken)
    {
        var work = WorkItem.Create(Id<ProcessingJob>.New(), null, PackageImportJobs.Stage, ResourcePool.Io, (int)JobPriority.UserAction, payload, LibraryTestBed.Start);
        return CreateStage().HandleAsync(new WorkItemContext(work, scheduler), cancellationToken);
    }

    private ImportPackageStage CreateStage() =>
        new(
            imports,
            sender,
            CreateSupport(),
            killing.Clock(set.Target.Clock),
            NullLogger<ImportPackageStage>.Instance,
            set.Reader(),
            killing.Matchers(new FileMatcherFactory()),
            tagOperations);

    private PackageMergeSupport CreateSupport() =>
        new(new AiProviderRegistry(providers, set.Target.Clock), sender, publisher, NullLogger<PackageMergeSupport>.Instance, availability);

    // Work started in a write counts as part of it, unless its context doesn't flow there; the user's click isn't.
    private static Task<bool> Outside(Func<Task<bool>> action)
    {
        using (ExecutionContext.SuppressFlow())
        {
            return Task.Run(action);
        }
    }

    // Runs once, on the merge's thread while its transaction is open.
    private void OnceInTheMerge(Action action)
    {
        var ran = false;
        imports.Changed += (_, _) =>
        {
            if (!ran && imports.Progress is { Stage: PackageImportStage.Merging, Done: > 0 })
            {
                ran = true;
                action();
            }
        };
    }

    // Replaces the scheduler with one that runs the import stage.
    private async Task<WatchedStage> StartWithStageAsync()
    {
        await scheduler.DisposeAsync();
        var stage = new WatchedStage(CreateStage());
        scheduler = CreateScheduler(stage);
        return stage;
    }

    // The scheduler waits for Resume, so the caller has the job's ID before the import runs.
    private async Task<Id<ProcessingJob>> EnqueueImportAsync()
    {
        scheduler.Pause();
        var request = new WorkItemRequest(PackageImportJobs.Stage, Payload: imports.Register(set.PackagePath).ToString());
        var jobId = await scheduler.EnqueueJobAsync(new JobRequest(PackageImportJobs.Job, "Import", JobPriority.UserAction, [request]), Token);
        return jobId;
    }

    private JobScheduler CreateScheduler(params IStageHandler[] handlers) => CreateScheduler(Library, handlers);

    private JobScheduler CreateScheduler(IOpenLibrary library, params IStageHandler[] handlers)
    {
        var limits = new Dictionary<ResourcePool, int> { [ResourcePool.Io] = 1, [ResourcePool.Cpu] = 1, [ResourcePool.Ai] = 1 };
        var created = new JobScheduler(library, handlers, limits, new JobProgressTracker(set.Target.Clock), set.Target.Clock, NullLogger.Instance);
        created.Start(startPaused: false);
        return created;
    }

    // Simulates a killed process: an exception the stage never catches, so none of its clean-up runs.
    private async Task KillAsync(PackageImportStage stage)
    {
        var id = imports.Register(set.PackagePath);
        EventHandler? handler = null;
        if (stage == PackageImportStage.Matching)
        {
            killing.KillMatching = true;
        }
        else
        {
            handler = (_, _) => killing.KillAtFinish = imports.Progress?.Stage == PackageImportStage.Finishing || killing.KillAtFinish;
            imports.Changed += handler;
        }

        try
        {
            await Assert.ThrowsAsync<OutOfMemoryException>(() => HandleAsync(id, Token));
        }
        finally
        {
            killing.KillMatching = false;
            killing.KillAtFinish = false;
            if (handler is not null)
            {
                imports.Changed -= handler;
            }
        }

        Assert.False(scheduler.IsPoolHeld(ResourcePool.Ai));
    }

    private List<string?> Pending() =>
        File.Exists(Layout.PendingImportBackupsPath) ? [.. File.ReadAllLines(Layout.PendingImportBackupsPath)] : [];

    private List<string?> Backups() =>
        Directory.Exists(Layout.BackupsDirectory) ? [.. Directory.EnumerateFiles(Layout.BackupsDirectory).Select(Path.GetFileName)] : [];

    private async Task<(Guid Report, byte[] Copy, List<string?> Backups)> SnapshotAsync() =>
        ((await Library.ImportReport.GetAsync(Token))!.Import.Id, await File.ReadAllBytesAsync(Layout.ImportedPackagePath, Token), Backups());

    private async Task AssertUnchangedAsync((Guid Report, byte[] Copy, List<string?> Backups) before)
    {
        var after = await SnapshotAsync();
        Assert.Equal(before.Report, after.Report);
        Assert.Equal(before.Copy, after.Copy);
        Assert.Equal(before.Backups, after.Backups);
        Assert.False(File.Exists(Layout.PartialImportedPackagePath));
        Assert.False(scheduler.IsPoolHeld(ResourcePool.Ai));
        Assert.False(scheduler.IsPoolPaused(ResourcePool.Ai));
    }

    // Throws what the stage never catches, where the test says.
    private sealed class Killing
    {
        public bool KillMatching { get; set; }

        public bool KillAtFinish { get; set; }

        public TimeProvider Clock(TimeProvider inner) => new KillingClock(this, inner);

        public IFileMatcherFactory Matchers(IFileMatcherFactory inner) => new KillingMatchers(this, inner);

        private sealed class KillingClock(Killing killing, TimeProvider inner) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() =>
                killing.KillAtFinish ? throw new OutOfMemoryException("Simulated kill.") : inner.GetUtcNow();
        }

        private sealed class KillingMatchers(Killing killing, IFileMatcherFactory inner) : IFileMatcherFactory
        {
            public Task<IFileMatcher> CreateAsync(IMediaItemRepository items, FileMatcherOptions options, CancellationToken cancellationToken = default) =>
                killing.KillMatching ? throw new OutOfMemoryException("Simulated kill.") : inner.CreateAsync(items, options, cancellationToken);
        }
    }

    // The real stage, with its token for the test.
    private sealed class WatchedStage(ImportPackageStage stage) : IStageHandler
    {
        private CancellationToken token;
        private int ended;

        public string Stage => stage.Stage;

        public ResourcePool Pool => stage.Pool;

        public int Ended => Volatile.Read(ref ended);

        // Returns also when the token isn't cancelled in time, so a merge that isn't stopped commits and fails the test.
        public void WaitForCancel(Action? repeat = null)
        {
            var limit = TestWait.Scale(TestWait.DefaultTimeout);
            var startedAt = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(startedAt) < limit && !token.WaitHandle.WaitOne(50))
            {
                repeat?.Invoke();
            }
        }

        public async Task HandleAsync(WorkItemContext context, CancellationToken cancellationToken)
        {
            token = cancellationToken;
            try
            {
                await stage.HandleAsync(context, cancellationToken);
            }
            finally
            {
                Interlocked.Increment(ref ended);
            }
        }
    }

    private sealed class StubAvailability : IModelAvailability
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public bool Installed { get; set; } = true;

        public Task<bool> IsInstalledAsync(ModelPurpose purpose, CancellationToken cancellationToken) =>
            Task.FromResult(Installed && purpose == ModelPurpose.Embedding);
    }

    // Makes real backups, and records the analysis it's asked to queue.
    private sealed class BackupSender(LibraryTestBed bed) : FakeSender
    {
        public bool Fails { get; set; }

        public CreateLibraryBackupFailure FailsWith { get; set; } = CreateLibraryBackupFailure.NotWritten;

        public List<AnalyzeItemsCommand> Analyses { get; } = [];

        // Backup names have the time in them.
        public void Tick() => bed.Clock.Advance(TimeSpan.FromMinutes(1));

        public override async Task<TResponse> Send<TResponse>(MediatR.IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is not CreateLibraryBackupCommand command)
            {
                return await base.Send(request, cancellationToken);
            }

            if (Fails)
            {
                return (TResponse)(object)new CreateLibraryBackupResult(null, FailsWith);
            }

            var session = new LibrarySession();
            // No library is open for the session, as while the job's library closes.
            var handler = new CreateLibraryBackupCommandHandler(session, bed.Store, NullLogger<CreateLibraryBackupCommandHandler>.Instance);
            return (TResponse)(object)await handler.Handle(command, cancellationToken);
        }

        protected override object? Handle(object request)
        {
            Analyses.Add(Assert.IsType<AnalyzeItemsCommand>(request));
            return Id<ProcessingJob>.New();
        }
    }
}
