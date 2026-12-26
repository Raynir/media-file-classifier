using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.LibraryPackages;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryBackups;

/// <summary>
/// The clean-up after a library opens (MFC-365, MFC-1196): only what the app put aside more than 14 days ago goes, and
/// never a damaged database.
/// </summary>
[Collection(PackageResolveLockCollection.Name)]
public sealed class KeptLibraryCleanupTests : IAsyncLifetime
{
    private RestoreTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Backups => bed.Layout.BackupsDirectory;

    public async ValueTask InitializeAsync() => bed = await RestoreTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task CleanUp_DeletesEveryExpiredRestoreAndUndo_AndNoneBefore14Days()
    {
        var first = (await bed.RestoreAsync(await bed.BackUpAsync())).Kept!;
        bed.Bed.Clock.Advance(TimeSpan.FromDays(1));
        var second = (await bed.SendAsync(new UndoLibraryRestoreCommand(first.Id), Token)).Kept!;
        bed.Bed.Clock.Advance(TimeSpan.FromDays(1));
        var third = (await bed.RestoreAsync(second.DatabasePath)).Kept!;
        await CleanUpAsync();

        // The undo moved the first one's data back, so only its empty folder was left.
        Assert.Equal([second.Id, third.Id], bed.BackupFolderNames());

        bed.Bed.Clock.Advance(LibraryRestorer.UndoPeriod - TimeSpan.FromDays(1) - TimeSpan.FromMilliseconds(1));
        await CleanUpAsync();
        Assert.Equal([second.Id, third.Id], bed.BackupFolderNames());

        bed.Bed.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await CleanUpAsync();
        Assert.Equal([third.Id], bed.BackupFolderNames());

        bed.Bed.Clock.Advance(TimeSpan.FromDays(1));
        await CleanUpAsync();
        Assert.Empty(bed.BackupFolderNames());
        Assert.Equal(RestoreTestBed.Before, await bed.DescribeAsync());
    }

    [Fact]
    public async Task CleanUp_LeavesEverythingThatIsntExpiredDataOfTheApp()
    {
        var kept = (await bed.RestoreAsync(await bed.BackUpAsync())).Kept!;
        var folder = Path.GetDirectoryName(kept.DatabasePath)!;
        Directory.CreateDirectory(Path.Combine(Backups, "before-restore-mine"));
        Directory.CreateDirectory(Path.Combine(Backups, "restoring-mine"));
        string[] others =
        [
            Path.Combine(folder, "notes.txt"),
            Path.Combine(folder, "covers", "my picture.jpg"),
            Path.Combine(Backups, "before-restore-mine", "library.db"),
            Path.Combine(Backups, "restoring-mine", "library.db"),
            Path.Combine(Backups, "library-v3-20200101-000000-000.db"),
            Path.Combine(Backups, "library-damaged-20200101-000000-000.db"),
            Path.Combine(Backups, "library-replaced-20200101.db"),
            Path.Combine(Backups, "library-replaced-20200101-000000-000.db.txt"),
        ];
        foreach (var other in others)
        {
            await File.WriteAllTextAsync(other, "kept", Token);
        }

        bed.Bed.Clock.Advance(LibraryRestorer.UndoPeriod);
        await CleanUpAsync();

        Assert.False(File.Exists(kept.DatabasePath));
        Assert.All(others, other => Assert.Equal("kept", File.ReadAllText(other)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanUp_ADamagedDatabase_IsKeptForGoodAsDamaged(bool undoneImport)
    {
        var expired = await KeepAsync(undoneImport);
        var bytes = await File.ReadAllBytesAsync(expired, Token);
        bytes.AsSpan(bytes.Length / 2, 8192).Fill(0xA5);
        await File.WriteAllBytesAsync(expired, bytes, Token);

        await CleanUpAsync();

        var damaged = Assert.Single(Directory.GetFiles(Backups, "library-damaged-*.db"));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(damaged, Token));
        Assert.False(File.Exists(expired));
        Assert.Empty(bed.Files.GetKept(bed.Layout));
        Assert.False(!undoneImport && Directory.Exists(Path.GetDirectoryName(expired)), "Its covers are deleted.");

        bed.Bed.Clock.Advance(TimeSpan.FromDays(1000));
        await CleanUpAsync();
        Assert.True(File.Exists(damaged));
    }

    [Fact]
    public async Task CleanUp_CoversWhoseDatabaseIsDeletedAlready_AreDeletedOnceExpired()
    {
        var kept = (await bed.RestoreAsync(await bed.BackUpAsync())).Kept!;
        await bed.Cleanup.Running;
        File.Delete(kept.DatabasePath);
        var folder = Path.GetDirectoryName(kept.DatabasePath)!;
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(folder, "covers")));

        await CleanUpAsync();
        Assert.True(Directory.Exists(folder));

        bed.Bed.Clock.Advance(LibraryRestorer.UndoPeriod);
        await CleanUpAsync();
        Assert.False(Directory.Exists(folder));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanUp_ADatabaseThatCantBeReadNow_StaysAndIsntCalledDamaged(bool undoneImport)
    {
        var expired = await KeepAsync(undoneImport);
        await using (new FileStream(expired, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await CleanUpAsync();
        }

        Assert.True(File.Exists(expired));
        Assert.Empty(Directory.GetFiles(Backups, "library-damaged-*"));

        await CleanUpAsync();
        Assert.False(File.Exists(expired));
        Assert.Empty(Directory.GetFiles(Backups, "library-damaged-*"));
    }

    [Fact]
    public async Task Restore_OfExpiredData_StopsTheCleanUp_AndGetsAllOfIt()
    {
        var kept = (await bed.RestoreAsync(await bed.BackUpAsync())).Kept!;
        await bed.Cleanup.Running;
        bed.Bed.Clock.Advance(LibraryRestorer.UndoPeriod);
        Task? cleaning = null;

        // The clean-up starts while the restore reads the folder it would delete.
        var restored = await bed.RestoreAsync(kept.DatabasePath, step =>
        {
            if (step.Stage == RestoreLibraryStage.Unpacking && cleaning is null)
            {
                bed.Cleanup.Start(bed.Session.Current!);
                cleaning = bed.Cleanup.Running;
            }
        });

        Assert.True(restored.Succeeded);
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
        await cleaning!;

        // Opening the library started it again, after the restore.
        await bed.Cleanup.Running;
        Assert.Equal([restored.Kept!.Id], bed.BackupFolderNames());
    }

    [Fact]
    public async Task CleanUp_OnOpening_DeletesWhatAKilledRestoreUnpacked()
    {
        var backup = await bed.BackUpAsync();
        var prepared = await bed.Files.PrepareAsync(backup, bed.Layout, bed.Bed.Folder.LibraryId, [], cancellationToken: Token);
        Assert.Equal([prepared.Folder], bed.BackupFolderNames());

        await bed.Session.SetCurrentAsync(null);
        Assert.True((await bed.SendAsync(new OpenLibraryCommand(bed.Layout.RootDirectory), Token)).Succeeded);
        await bed.Cleanup.Running;

        Assert.Empty(bed.BackupFolderNames());
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
    }

    [Fact]
    public async Task CleanUp_OfALibraryThatHasClosed_DoesntStart()
    {
        var library = bed.Session.Current!;
        var prepared = await bed.Files.PrepareAsync(await bed.BackUpAsync(), bed.Layout, bed.Bed.Folder.LibraryId, [], cancellationToken: Token);
        await bed.Session.SetCurrentAsync(null);

        bed.Cleanup.Start(library);
        await bed.Cleanup.Running;

        Assert.Equal([prepared.Folder], bed.BackupFolderNames());
    }

    // Data that a restore or an undone import replaced 14 days ago.
    private async Task<string> KeepAsync(bool undoneImport)
    {
        string path;
        if (undoneImport)
        {
            Directory.CreateDirectory(Backups);
            path = Path.Combine(Backups, LibraryLayout.ReplacedDatabaseName(LibraryTestBed.Start));
            await bed.Session.Current!.Maintenance.BackupAsync(path, Token);
        }
        else
        {
            path = (await bed.RestoreAsync(await bed.BackUpAsync())).Kept!.DatabasePath;
            await bed.Cleanup.Running;
        }

        bed.Bed.Clock.Advance(LibraryRestorer.UndoPeriod);
        return path;
    }

    private async Task CleanUpAsync()
    {
        await bed.Cleanup.Running;
        bed.Cleanup.Start(bed.Session.Current!);
        await bed.Cleanup.Running;
    }
}
