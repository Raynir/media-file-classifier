using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Libraries;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Import;
using MediaFileClassifier.Infrastructure.Tests.Jobs;
using MediaFileClassifier.UseCases;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.LibraryPackages.ExpireImportBackups;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using MediaFileClassifier.UseCases.LibraryPackages.UndoImport;
using MediatR;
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

        set.Target.Clock.Advance(PackageImport.UndoPeriod - TimeSpan.FromMinutes(1));
        await app.ExpireAsync();
        Assert.True(File.Exists(replaced));

        set.Target.Clock.Advance(TimeSpan.FromMinutes(1));
        await app.ExpireAsync();

        Assert.False(File.Exists(replaced));
        Assert.True(File.Exists(damaged));
    }

    private async Task<PackageImport> ImportAsync()
    {
        await RunAsync();
        Assert.True(imports.LastOutcome!.Succeeded, imports.LastOutcome.Error);
        return (await OverviewAsync()).Import;
    }

    // Hands the library to a session and the real restore, as in the app. The test's scheduler stops first.
    private async Task<App> OpenInAppAsync()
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
            .AddSingleton(imports)
            .AddMediatR(config => config.RegisterServicesFromAssembly(typeof(UseCasesModule).Assembly))

            // Without the folder check, which needs the file system services.
            .AddTransient<IRequestHandler<OpenLibraryCommand, OpenLibraryResult>>(_ => new OpenLibraryCommandHandler(
                set.Target.Store,
                session,
                settings,
                set.Target.Clock,
                NullLogger<OpenLibraryCommandHandler>.Instance))
            .BuildServiceProvider();
        return new App(session, services);
    }

    private sealed class App(LibrarySession session, ServiceProvider services) : IAsyncDisposable
    {
        public IOpenLibrary Library => session.Current!;

        public LibraryLayout Layout => Library.Layout;

        public Task<UndoPackageImportResult> UndoAsync(Guid importId) =>
            services.GetRequiredService<ISender>().Send(new UndoPackageImportCommand(importId), Token);

        public Task ExpireAsync() => services.GetRequiredService<ISender>().Send(new ExpireImportBackupsCommand(), Token);

        public async Task<bool> IsFavoriteAsync(Id<Domain.Media.MediaItem> id) => (await Library.Items.GetAsync(id, Token))!.IsFavorite;

        public async ValueTask DisposeAsync()
        {
            await session.DisposeAsync();
            await services.DisposeAsync();
        }
    }
}
