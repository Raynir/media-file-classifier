using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.LibraryPackages;
using Microsoft.Data.Sqlite;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Libraries;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Import;
using MediaFileClassifier.UseCases;
using MediaFileClassifier.UseCases.Libraries.CreateLibraryBackup;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Maintenance;

/// <summary>
/// Backing up the open library now and restoring a backup by its path, as the metadata import's undo does (MFC-1187), on a
/// real library database.
/// </summary>
public sealed class LibraryBackupAndRestoreTests : IAsyncLifetime
{
    private readonly LibrarySession session = new();
    private LibraryTestBed bed = null!;
    private ServiceProvider services = null!;
    private string directory = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ISender Sender => services.GetRequiredService<ISender>();

    public async ValueTask InitializeAsync()
    {
        bed = await LibraryTestBed.CreateAsync();
        directory = bed.Library.Layout.RootDirectory;
        await session.SetCurrentAsync(bed.Library);
        var settings = new ImportTestSettings();
        services = new ServiceCollection()
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton<TimeProvider>(bed.Clock)
            .AddSingleton<ILibraryStore>(bed.Store)
            .AddSingleton<ILibrarySession>(session)
            .AddSingleton<LibraryWorkRegistry>()
            .AddSingleton<PackageExports>()
            .AddSingleton<LibrarySwitcher>()
            .AddMediatR(config => config.RegisterServicesFromAssembly(typeof(UseCasesModule).Assembly))

            // Without the folder check, which needs the file system services.
            .AddTransient<IRequestHandler<OpenLibraryCommand, OpenLibraryResult>>(provider => new OpenLibraryCommandHandler(
                bed.Store,
                provider.GetRequiredService<LibrarySwitcher>(),
                settings,
                bed.Clock,
                NullLogger<OpenLibraryCommandHandler>.Instance))
            .BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        await session.DisposeAsync();
        await services.DisposeAsync();
        await bed.DisposeAsync();
    }

    [Fact]
    public async Task Backup_MakesACheckedBackupInTheBackupsFolder_ThatTheBackupListShows()
    {
        await AddItemsAsync(1, 20);

        var result = await Sender.Send(new CreateLibraryBackupCommand(), Token);

        Assert.True(result.Succeeded);
        var backup = result.Backup!;
        Assert.Equal(Path.Combine(directory, LibraryLayout.BackupsFolderName), Path.GetDirectoryName(backup.Path));
        Assert.Equal(Library.CurrentSchemaVersion, backup.SchemaVersion);
        Assert.Equal(bed.Clock.GetUtcNow(), backup.CreatedAt);
        Assert.True((await bed.Store.CheckBackupAsync(backup.Path, Token)).IsOk);
        Assert.Equal([backup.Path], bed.Store.GetBackups(directory).Select(listed => listed.Path));
        Assert.Equal([backup.Path], Directory.EnumerateFiles(Path.GetDirectoryName(backup.Path)!).ToList());
        Assert.Same(bed.Library, session.Current);
    }

    [Fact]
    public async Task Backup_TwoInTheSameMoment_AreRefusedWithoutReplacingTheFirst()
    {
        await AddItemsAsync(1, 5);
        var first = (await Sender.Send(new CreateLibraryBackupCommand(), Token)).Backup!;
        var size = new FileInfo(first.Path).Length;

        var second = await Sender.Send(new CreateLibraryBackupCommand(), Token);

        Assert.Equal(CreateLibraryBackupFailure.NotWritten, second.Failure);
        Assert.Equal(size, new FileInfo(first.Path).Length);
    }

    [Theory]
    [InlineData(13, LibraryWriteProblem.NoSpace)]
    [InlineData(14, LibraryWriteProblem.NotWritable)]
    [InlineData(8, LibraryWriteProblem.NotWritable)]
    [InlineData(1, LibraryWriteProblem.Other)]
    public void GetWriteProblem_SqliteError_NamesTheCause(int code, LibraryWriteProblem problem) =>
        Assert.Equal(problem, bed.Store.GetWriteProblem(new InvalidOperationException("wrapped", new SqliteException("write failed", code))));

    [Theory]
    [InlineData(112, LibraryWriteProblem.NoSpace)]
    [InlineData(39, LibraryWriteProblem.NoSpace)]
    [InlineData(19, LibraryWriteProblem.NotWritable)]
    [InlineData(32, LibraryWriteProblem.Other)]
    public void GetWriteProblem_FileError_NamesTheCause(int win32, LibraryWriteProblem problem) =>
        Assert.Equal(problem, bed.Store.GetWriteProblem(new IOException("write failed", unchecked((int)0x80070000) | win32)));

    [Fact]
    public void GetWriteProblem_AccessDenied_IsNotWritable() =>
        Assert.Equal(LibraryWriteProblem.NotWritable, bed.Store.GetWriteProblem(new UnauthorizedAccessException()));

    [Fact]
    public async Task Backup_Cancelled_ThrowsAndLeavesNoFile()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sender.Send(new CreateLibraryBackupCommand(), cancelled.Token));

        Assert.Empty(bed.Store.GetBackups(directory));
    }

    [Fact]
    public async Task Backup_NoLibraryOpen_Fails()
    {
        await session.SetCurrentAsync(null);

        var result = await Sender.Send(new CreateLibraryBackupCommand(), Token);

        Assert.Equal(CreateLibraryBackupFailure.NoLibrary, result.Failure);
    }

    [Fact]
    public async Task Restore_AFreshBackup_UndoesLaterChanges_KeepsTheReplacedDatabase_AndReopensTheLibrary()
    {
        await AddItemsAsync(1, 30);
        var backup = (await Sender.Send(new CreateLibraryBackupCommand(), Token)).Backup!;
        await AddItemsAsync(31, 5);
        bed.Clock.Tick();

        var result = await Sender.Send(new RestoreDatabaseCommand(backup.Path, IsDamaged: true), Token);

        Assert.True(result.Succeeded);
        Assert.True(result.Report!.IsOk);
        Assert.True(File.Exists(result.DamagedPath));
        Assert.True(File.Exists(backup.Path));
        var reopened = Assert.IsAssignableFrom<IOpenLibrary>(session.Current);
        Assert.NotSame(bed.Library, reopened);
        Assert.Equal(30, (await reopened.Items.GetPageAsync(0, 100, Token)).Count);

        // The replaced database holds the changes the restore undid, and isn't offered as a backup.
        Assert.Equal([backup.Path], bed.Store.GetBackups(directory).Select(listed => listed.Path));
    }

    [Fact]
    public async Task Restore_ABackupOutsideTheBackupsFolder_Works()
    {
        await AddItemsAsync(1, 10);
        var elsewhere = Path.Combine(Path.GetDirectoryName(directory)!, "outside-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            await bed.Library.Maintenance.BackupAsync(elsewhere, Token);
            await AddItemsAsync(11, 5);
            bed.Clock.Tick();

            var result = await Sender.Send(new RestoreDatabaseCommand(elsewhere, IsDamaged: true), Token);

            Assert.True(result.Succeeded);
            var reopened = Assert.IsAssignableFrom<IOpenLibrary>(session.Current);
            Assert.Equal(10, (await reopened.Items.GetPageAsync(0, 100, Token)).Count);
            Assert.True(File.Exists(elsewhere));
        }
        finally
        {
            File.Delete(elsewhere);
        }
    }

    [Fact]
    public async Task Restore_MissingBackup_ChangesNothing()
    {
        await AddItemsAsync(1, 5);

        var result = await Sender.Send(new RestoreDatabaseCommand(Path.Combine(directory, "backups", "nothing.db"), IsDamaged: true), Token);

        Assert.Equal(RestoreLibraryFailure.BackupMissing, result.Failure);
        Assert.Same(bed.Library, session.Current);
        Assert.Equal(5, (await bed.Library.Items.GetPageAsync(0, 100, Token)).Count);
    }

    [Fact]
    public async Task Restore_NoLibraryOpen_Fails()
    {
        await session.SetCurrentAsync(null);

        var result = await Sender.Send(new RestoreDatabaseCommand("x.db", IsDamaged: true), Token);

        Assert.Equal(RestoreLibraryFailure.NoLibrary, result.Failure);
    }

    private async Task AddItemsAsync(int first, int count)
    {
        for (var number = first; number < first + count; number++)
        {
            await bed.Library.Items.AddAsync(bed.NewItem(number), Token);
        }
    }
}
