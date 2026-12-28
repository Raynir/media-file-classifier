using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Libraries;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Import;
using MediaFileClassifier.Infrastructure.Tests.Jobs;
using MediaFileClassifier.UseCases;
using MediaFileClassifier.UseCases.Activity;
using MediaFileClassifier.UseCases.Libraries.CheckFolderAvailability;
using MediaFileClassifier.UseCases.Libraries.CreateLibraryBackup;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExpireImportBackups;
using MediaFileClassifier.UseCases.LibraryPackages.ImportChanges;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ImportReport;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using MediaFileClassifier.UseCases.LibraryPackages.UndoImport;
using MediaFileClassifier.UseCases.Maintenance.CheckIntegrity;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// Undo and expiry of the backup of a real import (MFC-494).
/// </summary>
public sealed partial class ImportPackageStageTests
{
    [Fact]
    public async Task Undo_AfterAnImport_GivesBackTheLibraryAsItWas()
    {
        await FavoriteInPackageAsync("album/beach.jpg");
        var id = (await ImportAsync()).Id;
        var backup = Assert.Single(Backups());
        await using var app = await OpenInAppAsync();

        var result = await app.UndoAsync(id);

        Assert.Equal(UndoImportOutcome.Done, result.Outcome);
        Assert.False(await app.IsFavoriteAsync(Target("beach").Id));
        Assert.Null(await app.Library.ImportReport.GetAsync(Token));
        Assert.False(File.Exists(app.Layout.ImportedPackagePath));
        Assert.Null(imports.LastOutcome);
        Assert.DoesNotContain(backup, Backups());
        Assert.Equal(Path.GetFileName(result.DatabasePath), Assert.Single(Backups()));
        Assert.True(LibraryLayout.TryParseReplacedDatabaseName(Path.GetFileName(result.DatabasePath!), out _));
        Assert.Equal(UndoImportOutcome.NoReport, (await app.UndoAsync(id)).Outcome);
        var row = Assert.Single(await app.ActivityAsync());
        Assert.Equal((ActivityEventType.LibraryImport, 1L), (row.Type, row.Count(ActivityCounts.Undone)));
    }

    [Fact]
    public async Task Undo_AfterResolvingMatchesAndConflicts_RevertsThoseToo()
    {
        await FavoriteInPackageAsync("album/name.jpg");
        await ConflictOnFavoriteInPackageAsync("beach.jpg");
        var id = (await ImportAsync()).Id;
        await MergeAsync(("name.jpg", "name"));
        var conflicts = await Library.ImportReport.GetConflictsAsync(Token);
        await Resolver().Handle(new ResolvePackageConflictsCommand([.. conflicts.Select(conflict => conflict.Id)], PackageConflictDecision.TakeIncoming), Token);
        Assert.True(await IsFavoriteAsync("name"));
        Assert.True(await IsFavoriteAsync("beach"));
        await using var app = await OpenInAppAsync();

        var result = await app.UndoAsync(id);

        Assert.Equal(UndoImportOutcome.Done, result.Outcome);
        Assert.False(await app.IsFavoriteAsync(Target("name").Id));
        Assert.False(await app.IsFavoriteAsync(Target("beach").Id));
    }

    [Fact]
    public async Task Undo_AfterAnImportRunByTheScheduler_BringsNoImportJobBackButKeepsOtherQueuedJobs()
    {
        var stage = await StartWithStageAsync();
        scheduler.PausePool(ResourcePool.Cpu);
        var other = new ProcessingJob
        {
            Id = Id<ProcessingJob>.New(),
            Type = "other",
            Description = "Other",
            State = ProcessingJobState.Queued,
            CreatedAt = LibraryTestBed.Start,
        };
        await Library.Jobs.AddJobAsync(other, [WorkItem.Create(other.Id, null, "other", ResourcePool.Cpu, 0, null, LibraryTestBed.Start)], Token);
        var import = await EnqueueImportAsync();
        scheduler.Resume();
        await Library.Jobs.UntilStateAsync(import, ProcessingJobState.Completed);
        Assert.Equal(1, stage.Ended);
        var id = (await OverviewAsync()).Import.Id;
        await using var app = await OpenInAppAsync();

        var result = await app.UndoAsync(id);

        Assert.Equal(UndoImportOutcome.Done, result.Outcome);
        Assert.Null(await app.Library.Jobs.GetJobAsync(import, Token));
        Assert.Equal(other.Id, Assert.Single(await app.Library.Jobs.GetUnfinishedJobsAsync(Token)).Id);
    }

    [Fact]
    public async Task Undo_AfterASecondImport_KeepsTheFirstReportWithoutUndo()
    {
        var first = await ImportAsync();
        sender.Tick();
        var second = await ImportAsync();
        await using var app = await OpenInAppAsync();

        var result = await app.UndoAsync(second.Id);

        Assert.Equal(UndoImportOutcome.Done, result.Outcome);
        var kept = (await app.Library.ImportReport.GetAsync(Token))!.Import;
        Assert.Equal(first.Id, kept.Id);
        Assert.Null(kept.BackupFileName);
        Assert.Equal(UndoImportOutcome.Expired, (await app.UndoAsync(first.Id)).Outcome);
    }

    [Theory]
    [InlineData(true, UndoImportOutcome.BackupDamaged)]
    [InlineData(false, UndoImportOutcome.Expired)]
    public async Task Undo_WithABadBackup_LeavesTheLibraryAsItIs(bool damaged, UndoImportOutcome expected)
    {
        await FavoriteInPackageAsync("album/beach.jpg");
        var import = await ImportAsync();
        var backup = Path.Combine(Layout.BackupsDirectory, import.BackupFileName!);
        if (damaged)
        {
            await File.WriteAllTextAsync(backup, "not a database", Token);
        }
        else
        {
            File.Delete(backup);
        }

        await using var app = await OpenInAppAsync();

        var result = await app.UndoAsync(import.Id);

        Assert.Equal(expected, result.Outcome);
        Assert.True(await app.IsFavoriteAsync(Target("beach").Id));
        Assert.Equal(import.Id, (await app.Library.ImportReport.GetAsync(Token))!.Import.Id);
    }

    [Fact]
    public async Task Undo_WhileAnImportIsUnfinished_IsRefused()
    {
        var import = await ImportAsync();
        await StartWithStageAsync();
        await EnqueueImportAsync();
        await using var app = await OpenInAppAsync();

        Assert.Equal(UndoImportOutcome.ImportRunning, (await app.UndoAsync(import.Id)).Outcome);
        Assert.Equal([import.BackupFileName], Backups());
    }

    // MFC-365: the undo closes and opens the library itself, so it must not wait for the switch that waits for it.
    [Theory]
    [InlineData("before the library closes")]
    [InlineData("while it's closed")]
    [InlineData("during the check at the end")]
    public async Task Undo_AnotherLibraryIsOpenedMeanwhile_ThatOneOpensOnceTheUndoHasEnded(string when)
    {
        await FavoriteInPackageAsync("album/beach.jpg");
        var import = await ImportAsync();
        await using var app = await OpenInAppAsync();
        var first = app.Layout.RootDirectory;
        var other = await CreateOtherLibraryAsync();
        Task<OpenLibraryResult>? switching = null;
        undoStep.Reached = async step =>
        {
            if (step == when)
            {
                undoStep.Reached = _ => Task.CompletedTask;
                switching = await ClickAsync(() => app.Sender.Send(new OpenLibraryCommand(other), Token));
            }
        };

        var undone = await app.UndoAsync(import.Id).WaitAsync(TimeSpan.FromSeconds(60), Token);
        Assert.NotNull(switching);
        var opened = await switching.WaitAsync(TimeSpan.FromSeconds(60), Token);

        Assert.Equal(UndoImportOutcome.Done, undone.Outcome);
        Assert.True(opened.Succeeded);
        Assert.Equal(other, app.Layout.RootDirectory);
        Assert.Empty(await app.ActivityAsync());

        Assert.True((await app.Sender.Send(new OpenLibraryCommand(first), Token)).Succeeded);
        Assert.False(await app.IsFavoriteAsync(Target("beach").Id));
        Assert.Null(await app.Library.ImportReport.GetAsync(Token));
        Assert.Single(await app.ActivityAsync());
    }

    [Fact]
    public async Task Undo_TheLibraryIsClosedMeanwhile_ItClosesOnceTheUndoHasEnded()
    {
        var import = await ImportAsync();
        await using var app = await OpenInAppAsync();
        var library = app.Library;
        Task? closing = null;
        undoStep.Reached = async step =>
        {
            if (step == "while it's closed")
            {
                undoStep.Reached = _ => Task.CompletedTask;
                closing = await ClickAsync(() => app.Switcher.CloseAsync(library));
            }
        };

        var undone = await app.UndoAsync(import.Id).WaitAsync(TimeSpan.FromSeconds(60), Token);
        Assert.NotNull(closing);
        await closing.WaitAsync(TimeSpan.FromSeconds(60), Token);

        Assert.Equal(UndoImportOutcome.Done, undone.Outcome);
        Assert.Null(app.Session.Current);
    }

    // A restore takes the clean-up's gate first and the switcher's turn second. An undo in the other order never ends.
    [Fact]
    public async Task Undo_ARestoreStartsMeanwhile_BothEnd()
    {
        var import = await ImportAsync();
        await using var app = await OpenInAppAsync();
        var library = app.Library;
        Task? restoring = null;
        undoStep.Reached = async step =>
        {
            if (step == "before the library closes")
            {
                undoStep.Reached = _ => Task.CompletedTask;
                restoring = await ClickAsync(async () =>
                {
                    using (await app.Cleanup.PauseAsync(Token))
                    {
                        await app.Switcher.CloseAsync(library);
                    }
                });
            }
        };

        var undone = await app.UndoAsync(import.Id).WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.NotNull(restoring);
        await restoring.WaitAsync(TimeSpan.FromSeconds(30), Token);

        Assert.Equal(UndoImportOutcome.Done, undone.Outcome);
    }

    [Fact]
    public async Task Undo_WhileResolving_IsBusy()
    {
        var import = await ImportAsync();
        await using var app = await OpenInAppAsync();
        await PackageResolveLock.Gate.WaitAsync(Token);
        try
        {
            Assert.Equal(UndoImportOutcome.Busy, (await app.UndoAsync(import.Id)).Outcome);
        }
        finally
        {
            PackageResolveLock.Gate.Release();
        }
    }

    [Fact]
    public async Task Expiry_After14Days_DeletesTheBackupAndRefusesUndo()
    {
        var import = await ImportAsync();
        await using var app = await OpenInAppAsync();

        set.Target.Clock.Advance(PackageImport.UndoPeriod - TimeSpan.FromMinutes(1));
        await app.ExpireAsync();
        Assert.Equal([import.BackupFileName], Backups());

        set.Target.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(UndoImportOutcome.Expired, (await app.UndoAsync(import.Id)).Outcome);
        await app.ExpireAsync();

        Assert.Empty(Backups());
        Assert.Null((await app.Library.ImportReport.GetAsync(Token))!.Import.BackupFileName);
    }

    [Fact]
    public async Task Expiry_DeletesAReplacedDatabaseAfter14DaysAndNoDamagedOne()
    {
        var import = await ImportAsync();
        await using var app = await OpenInAppAsync();
        var replaced = (await app.UndoAsync(import.Id)).DatabasePath!;
        var damaged = Path.Combine(app.Layout.BackupsDirectory, "library-damaged-20261001-000000-000.db");
        await File.WriteAllTextAsync(damaged, "kept", Token);
        await File.WriteAllTextAsync(replaced + "-wal", string.Empty, Token);

        set.Target.Clock.Advance(PackageImport.UndoPeriod - TimeSpan.FromMinutes(1));
        await app.ExpireAsync();
        Assert.True(File.Exists(replaced));

        set.Target.Clock.Advance(TimeSpan.FromMinutes(1));
        await app.ExpireAsync();

        Assert.False(File.Exists(replaced));
        Assert.False(File.Exists(replaced + "-wal"));
        Assert.True(File.Exists(damaged));
    }

    [Fact]
    public async Task Changes_SinceTheImport_AreCounted()
    {
        await FavoriteInPackageAsync("album/name.jpg");
        var import = await ImportAsync();
        await using var app = await OpenInAppAsync();
        Assert.Equal(new ImportChangeCounts(0, 0, 0, 0, 0), await app.ChangesAsync(import.Id));

        set.Target.Clock.Advance(TimeSpan.FromMinutes(1));
        var now = set.Target.Clock.GetUtcNow();
        await app.Library.Items.SetFavoriteAsync([Target("beach").Id], true, now, Token);
        Assert.True(await app.Library.Collections.AddAsync(Collection.Create("Later", now), Token));

        var changes = await app.ChangesAsync(import.Id);
        Assert.Equal(new ImportChangeCounts(1, 0, 0, 0, 1), changes);
        Assert.Equal(2, changes!.Total);

        await app.Library.CustomFields.AddAsync(new CustomField { Id = Id<CustomField>.New(), Name = "Event", Type = CustomFieldType.Choice }, ["Trip"], Token);
        changes = await app.ChangesAsync(import.Id);
        Assert.Equal((1, 3), (changes!.CustomFieldsChanged, changes.Total));
        Assert.Null(await app.ChangesAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Changes_AfterResolving_CountTheResolvedItems()
    {
        await FavoriteInPackageAsync("album/name.jpg");
        var import = await ImportAsync();
        set.Target.Clock.Advance(TimeSpan.FromMinutes(1));
        await MergeAsync(("name.jpg", "name"));
        await using var app = await OpenInAppAsync();

        Assert.Equal(1, (await app.ChangesAsync(import.Id))!.EditedItems);
    }

    [Fact]
    public async Task Changes_AddedRemovedAndAnalysedItems_AreCounted()
    {
        var import = await ImportAsync();
        await using var app = await OpenInAppAsync();
        var later = set.Target.Clock.GetUtcNow() + TimeSpan.FromMinutes(1);
        await ExecuteAsync(FormattableString.Invariant($"UPDATE media_item SET imported_at = {later.ToUnixTimeMilliseconds()} WHERE id = '{Target("name").Id.Value}'"));
        await ExecuteAsync(FormattableString.Invariant($"DELETE FROM media_item WHERE id = '{Target("beach").Id.Value}'"));
        var model = await app.Library.Models.GetOrAddAsync(new ModelIdentity("local", "ocr", "1"), later, Token);
        var run = AnalysisRun.Start(Target("name").Id, AnalyzerKeys.Ocr, model, null, later);
        run.Complete(later);
        await app.Library.AnalyzerStates.ApplyRunAsync(run, [], [], 1, AnalyzerState.Done(Target("name").Id, AnalyzerKeys.Ocr, run.Id, later), Token);

        var changes = await app.ChangesAsync(import.Id);

        // The re-dated item counts as added, so one of the items the import left is gone besides the deleted one.
        Assert.Equal((1, 2, 1), (changes!.ItemsAdded, changes.ItemsRemoved, changes.AnalysisResults));
    }

    [Fact]
    public async Task Undo_DatabaseThatCannotBeMoved_LeavesTheImportedLibraryOpen()
    {
        await FavoriteInPackageAsync("album/beach.jpg");
        var id = (await ImportAsync()).Id;
        await using var app = await OpenInAppAsync();

        // SQLite can still open it, but nothing can rename it.
        await using var held = new FileStream(app.Layout.DatabasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var result = await app.UndoAsync(id);

        Assert.Equal(UndoImportOutcome.NotReplaced, result.Outcome);
        Assert.True(await app.IsFavoriteAsync(Target("beach").Id));
        Assert.Equal(id, (await app.Library.ImportReport.GetAsync(Token))!.Import.Id);
        Assert.Single(Backups());
    }

    [Fact]
    public async Task Undo_BackupThatDoesNotOpen_PutsTheImportedLibraryBack()
    {
        await FavoriteInPackageAsync("album/beach.jpg");
        var id = (await ImportAsync()).Id;
        await ReplaceWithOtherDatabaseAsync(Path.Combine(Layout.BackupsDirectory, Assert.Single(Backups())!));
        await using var app = await OpenInAppAsync();

        var result = await app.UndoAsync(id);

        Assert.Equal(UndoImportOutcome.OpenFailed, result.Outcome);
        Assert.True(await app.IsFavoriteAsync(Target("beach").Id));
        Assert.Equal(id, (await app.Library.ImportReport.GetAsync(Token))!.Import.Id);
    }

    [Fact]
    public async Task Undo_NeitherBackupNorTheLibraryCanBePutInPlace_NamesTheKeptDatabase()
    {
        await FavoriteInPackageAsync("album/beach.jpg");
        var id = (await ImportAsync()).Id;
        await ReplaceWithOtherDatabaseAsync(Path.Combine(Layout.BackupsDirectory, Assert.Single(Backups())!));
        var backups = Layout.BackupsDirectory;
        FileStream? held = null;

        // Once the restored file fails to open, the database that was moved aside is held, so it can't be moved back.
        await using var app = await OpenInAppAsync(() =>
            held ??= new FileStream(Assert.Single(Directory.GetFiles(backups, "library-replaced-*.db")), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        try
        {
            var result = await app.UndoAsync(id);

            Assert.Equal(UndoImportOutcome.NotPutBack, result.Outcome);
            Assert.Equal(held!.Name, result.DatabasePath);
            Assert.True(File.Exists(result.DatabasePath));
        }
        finally
        {
            held?.Dispose();
        }
    }

    [Fact]
    public async Task OpeningALibrary_AfterTheUndoPeriod_DeletesTheImportsBackup()
    {
        await ImportAsync();
        await using var app = await OpenInAppAsync();
        set.Target.Clock.Advance(PackageImport.UndoPeriod);
        var opener = new OpenLibraryCommandHandler(
            set.Target.Store, app.Switcher, new ImportTestSettings(), set.Target.Clock, NullLogger<OpenLibraryCommandHandler>.Instance, app.Sender);
        var directory = app.Layout.RootDirectory;
        await app.Session.SetCurrentAsync(null);

        var opened = await opener.Handle(new OpenLibraryCommand(directory), Token);

        Assert.True(opened.Succeeded);
        Assert.Empty(Backups());
        Assert.Null((await app.Library.ImportReport.GetAsync(Token))!.Import.BackupFileName);
    }

    // A valid SQLite database that isn't a library: it passes the backup check but doesn't open.
    private static async Task ReplaceWithOtherDatabaseAsync(string path)
    {
        File.Delete(path);
        await using var other = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        await other.OpenAsync(Token);
        await using var command = other.CreateCommand();
        command.CommandText = "CREATE TABLE notes (text TEXT)";
        await command.ExecuteNonQueryAsync(Token);
    }

    [Fact]
    public async Task Changes_ItemsAddedWhileTheImportRan_CountAsAdded()
    {
        var import = await ImportAsync();
        await using var app = await OpenInAppAsync();
        var finished = import.FinishedAt.ToUnixTimeMilliseconds();
        await ExecuteAsync(FormattableString.Invariant($"UPDATE package_import SET started_at = {finished - 60_000}"));
        await ExecuteAsync(FormattableString.Invariant($"UPDATE media_item SET imported_at = {finished - 120_000}"));
        await ExecuteAsync(FormattableString.Invariant($"UPDATE media_item SET imported_at = {finished - 1_000} WHERE id = '{Target("name").Id.Value}'"));

        var changes = await app.ChangesAsync(import.Id);

        Assert.Equal((1, 0, 0), (changes!.ItemsAdded, changes.ItemsRemoved, changes.EditedItems));
    }

    [Fact]
    public async Task Changes_ItemAddedDuringTheImportAndRemovedSince_IsNeitherAddedNorRemoved()
    {
        var import = await ImportAsync();
        await using var app = await OpenInAppAsync();
        var finished = import.FinishedAt.ToUnixTimeMilliseconds();
        await ExecuteAsync(FormattableString.Invariant($"UPDATE package_import SET started_at = {finished - 60_000}"));
        await ExecuteAsync(FormattableString.Invariant($"UPDATE media_item SET imported_at = {finished - 120_000}"));
        await ExecuteAsync(FormattableString.Invariant($"UPDATE media_item SET imported_at = {finished - 1_000} WHERE id = '{Target("name").Id.Value}'"));
        var item = await app.Library.Items.GetAsync(Target("name").Id, Token);
        item!.ChangeStatus(MediaItemStatus.Excluded, import.FinishedAt + TimeSpan.FromMinutes(1), "Removed by the user");
        await app.Library.Items.UpdateAsync(item, Token);

        var changes = await app.ChangesAsync(import.Id);

        Assert.Equal((0, 0), (changes!.ItemsAdded, changes.ItemsRemoved));
    }

    [Theory]
    [InlineData(ProcessingJobState.Completed, 1)]
    [InlineData(ProcessingJobState.Failed, 0)]
    public async Task Activity_OnlyAFinishedImport_GetsARow(ProcessingJobState state, int rows)
    {
        var import = await ImportAsync();
        await using var app = await OpenInAppAsync();

        await app.RecordJobAsync(PackageImportJobs.Job, state);

        var recorded = await app.ActivityAsync();
        Assert.Equal(rows, recorded.Count);
        if (rows == 1)
        {
            Assert.Equal(7, recorded[0].Count(ActivityCounts.Matched));
            Assert.Equal(import.FinishedAt.ToUnixTimeMilliseconds(), recorded[0].Count(ActivityCounts.MetadataImport));
        }
    }

    [Fact]
    public async Task Changes_ExcludedItems_CountAsRemoved()
    {
        var import = await ImportAsync();
        await using var app = await OpenInAppAsync();
        var later = set.Target.Clock.GetUtcNow() + TimeSpan.FromMinutes(1);
        await ExecuteAsync(FormattableString.Invariant($"UPDATE media_item SET status = {(int)MediaItemStatus.Excluded}, status_changed_at = {later.ToUnixTimeMilliseconds()} WHERE id = '{Target("beach").Id.Value}'"));

        Assert.Equal(1, (await app.ChangesAsync(import.Id))!.ItemsRemoved);
    }

    // MFC-365: the package copy isn't part of a backup, so the older report meets the newer import's package.
    [Fact]
    public async Task Review_AfterARestoreToBeforeASecondImport_DoesNotUseTheSecondPackage()
    {
        await RunAsync();
        var size = new FileInfo(set.PackagePath).Length;
        sender.Tick();
        var backup = (await sender.Send(new CreateLibraryBackupCommand { Library = Library }, Token)).Backup!.Path;

        sender.Tick();

        // Another export of the same items a moment later: other values, the same size.
        await FavoriteInPackageAsync("album/name.jpg");
        await ExecuteAsync(set.PackagePath, "UPDATE manifest SET value = replace(value, substr(value, 1, 23), strftime('%Y-%m-%dT%H:%M:%f', substr(value, 1, 23), '+0.001 seconds')) WHERE key = 'created_at'");
        Assert.Equal(size, new FileInfo(set.PackagePath).Length);
        await RunAsync();
        await using var app = await OpenInAppAsync();
        Assert.True((await app.Sender.Send(new RestoreLibraryFromBackupCommand(backup), Token)).Succeeded);

        await using var restored = CreateScheduler(app.Library);
        var merged = await new ResolvePackageImportHandler(CreateSupport(), set.Target.Clock, NullLogger<ResolvePackageImportHandler>.Instance, new CurrentJobSystem(restored), set.Reader())
            .Handle(new MergePackageMatchesCommand([new PackageMergePair(Package("name.jpg"), Target("name").Id)]), Token);
        var details = await new GetPackageReviewDetailsQueryHandler(app.Session, set.Reader()).Handle(new GetPackageReviewDetailsQuery([Package("name.jpg")]), Token);

        Assert.Equal(PackageResolveOutcome.PackageCopyChanged, merged.Outcome);
        Assert.False(await app.IsFavoriteAsync(Target("name").Id));
        Assert.Equal(PackageResolveOutcome.PackageCopyChanged, details.Outcome);
        Assert.Empty(details.Items);
    }

    // Starts what the user does meanwhile, which isn't part of the undo's flow, and doesn't wait for its end.
    private static Task<T> ClickAsync<T>(Func<T> start)
        where T : Task
    {
        using (ExecutionContext.SuppressFlow())
        {
            return Task.Factory.StartNew(start, Token, TaskCreationOptions.None, TaskScheduler.Default);
        }
    }

    private async Task<string> CreateOtherLibraryAsync()
    {
        await using var other = await set.Target.Store.CreateAsync(Path.GetDirectoryName(Layout.RootDirectory)!, "other", Token);
        return other.Layout.RootDirectory;
    }

    private async Task<PackageImport> ImportAsync()
    {
        await RunAsync();
        Assert.True(imports.LastOutcome!.Succeeded, imports.LastOutcome.Error);
        return (await OverviewAsync()).Import;
    }

    // Hands the library to a session and the real restore, as in the app. The test's scheduler stops first.
    private async Task<App> OpenInAppAsync(Action? afterFailedOpen = null)
    {
        await scheduler.DisposeAsync();
        reopened = true;
        var session = new LibrarySession();
        await session.SetCurrentAsync(Library);
        var settings = new ImportTestSettings();
        var services = new ServiceCollection()
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton<TimeProvider>(set.Target.Clock)
            .AddSingleton<ILibraryStore>(set.Target.Store)
            .AddSingleton<ILibrarySession>(session)
            .AddSingleton<LibraryWorkRegistry>()
            .AddSingleton<PackageExports>()
            .AddSingleton<LibrarySwitcher>()
            .AddSingleton(imports)
            .AddSingleton<ActivityChanges>()
            .AddSingleton<ILibraryRestoreFiles>(CreateRestoreFiles())
            .AddSingleton<KeptLibraryCleanup>()
            .AddSingleton<LibraryRestorer>()
            .AddMediatR(config => config.RegisterServicesFromAssembly(typeof(UseCasesModule).Assembly))

            // Without the folder check, which needs the file system services.
            .AddTransient<IRequestHandler<OpenLibraryCommand, OpenLibraryResult>>(provider => new HookedOpen(
                new OpenLibraryCommandHandler(set.Target.Store, provider.GetRequiredService<LibrarySwitcher>(), settings, set.Target.Clock, NullLogger<OpenLibraryCommandHandler>.Instance),
                afterFailedOpen,
                undoStep))
            .AddSingleton(undoStep)
            .AddTransient(typeof(IPipelineBehavior<,>), typeof(UndoSteps<,>))
            .AddTransient<IRequestHandler<CheckFolderAvailabilityCommand, IReadOnlyList<IndexedFolder>>, NoFolderCheck>()
            .BuildServiceProvider();
        return new App(session, services);
    }

    private LibraryRestoreFiles CreateRestoreFiles() => new(
        new LibraryBackupFiles(set.Target.Store, set.Target.Clock, NullLogger<LibraryBackupFiles>.Instance),
        set.Target.Store,
        set.Target.Clock,
        NullLogger<LibraryRestoreFiles>.Instance);

    private readonly UndoStep undoStep = new();

    // Tells where an undo is.
    private sealed class UndoStep
    {
        public Func<string, Task> Reached { get; set; } = _ => Task.CompletedTask;
    }

    private sealed class UndoSteps<TRequest, TResponse>(UndoStep step) : IPipelineBehavior<TRequest, TResponse>
        where TRequest : notnull
    {
        public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        {
            if (request is RestoreDatabaseCommand)
            {
                await step.Reached("before the library closes");
            }
            else if (request is CheckLibraryIntegrityQuery)
            {
                await step.Reached("during the check at the end");
            }

            return await next(cancellationToken);
        }
    }

    private sealed class HookedOpen(OpenLibraryCommandHandler inner, Action? afterFailure, UndoStep step) : IRequestHandler<OpenLibraryCommand, OpenLibraryResult>
    {
        public async Task<OpenLibraryResult> Handle(OpenLibraryCommand request, CancellationToken cancellationToken)
        {
            await step.Reached("while it's closed");
            var result = await inner.Handle(request, cancellationToken);
            if (!result.Succeeded)
            {
                afterFailure?.Invoke();
            }

            return result;
        }
    }

    private sealed class NoFolderCheck : IRequestHandler<CheckFolderAvailabilityCommand, IReadOnlyList<IndexedFolder>>
    {
        public Task<IReadOnlyList<IndexedFolder>> Handle(CheckFolderAvailabilityCommand request, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IndexedFolder>>([]);
    }

    private sealed class App(LibrarySession session, ServiceProvider services) : IAsyncDisposable
    {
        public IOpenLibrary Library => session.Current!;

        public ILibrarySession Session => session;

        public KeptLibraryCleanup Cleanup => services.GetRequiredService<KeptLibraryCleanup>();

        public LibrarySwitcher Switcher => services.GetRequiredService<LibrarySwitcher>();

        public ISender Sender => services.GetRequiredService<ISender>();

        public LibraryLayout Layout => Library.Layout;

        public Task<UndoPackageImportResult> UndoAsync(Guid importId) =>
            services.GetRequiredService<ISender>().Send(new UndoPackageImportCommand(importId), Token);

        public Task<ImportChangeCounts?> ChangesAsync(Guid importId) =>
            services.GetRequiredService<ISender>().Send(new GetImportChangesQuery(importId), Token);

        public async Task<IReadOnlyList<ActivityEvent>> ActivityAsync() =>
            (await Library.Activity.GetPageWithTotalAsync(ActivityFilter.All, 0, 10, Token)).Events;

        public Task RecordJobAsync(string type, ProcessingJobState state) =>
            new ActivityJobRecorder(new JobProgressTracker(services.GetRequiredService<TimeProvider>()), session, services.GetRequiredService<ISender>(), NullLogger<ActivityJobRecorder>.Instance)
                .RecordAsync(new JobFinishedEventArgs(new JobProgress(Id<ProcessingJob>.New(), type, "Import", [], null), state), Token);

        // What opening the library does.
        public async Task ExpireAsync()
        {
            await services.GetRequiredService<ISender>().Send(new ExpireImportBackupsCommand(), Token);
            var cleanup = services.GetRequiredService<KeptLibraryCleanup>();
            cleanup.Start(Library);
            await cleanup.Running;
        }

        public async Task<bool> IsFavoriteAsync(Id<Domain.Media.MediaItem> id) => (await Library.Items.GetAsync(id, Token))!.IsFavorite;

        public async ValueTask DisposeAsync()
        {
            await session.DisposeAsync();
            await services.DisposeAsync();
        }
    }
}
