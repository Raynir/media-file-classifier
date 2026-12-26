using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.LibraryPackages;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryBackups;

/// <summary>
/// Restoring the open library from a backup and undoing it (MFC-365) on real library files: whatever fails, is cancelled
/// or is killed, the library's data is open or kept where the result says.
/// </summary>
[Collection(PackageResolveLockCollection.Name)]
public sealed class RestoreLibraryTests : IAsyncLifetime
{
    private RestoreTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await RestoreTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task Restore_ThenUndo_GoesBackAndForth_AndKeepsWhatEachReplaced()
    {
        var backup = await bed.BackUpAsync();
        var steps = new List<RestoreLibraryStage>();

        var restored = await bed.RestoreAsync(backup, step => steps.Add(step.Stage));

        Assert.True(restored.Succeeded);
        Assert.False(restored.OtherIsOpen);
        Assert.Equal(RestoreTestBed.Before, await bed.DescribeAsync());
        Assert.Equal(RestoreTestBed.After, RestoreTestBed.DescribeKept(restored.Kept!.DatabasePath));
        Assert.Equal(
            [RestoreLibraryStage.Unpacking, RestoreLibraryStage.Closing, RestoreLibraryStage.Replacing, RestoreLibraryStage.Opening],
            steps.Distinct());
        await bed.Cleanup.Running;
        Assert.Equal([restored.Kept.Id], bed.BackupFolderNames());

        // Changes made since the restore are kept too, but no undo is offered for them.
        await bed.AddItemsAsync(20, 1);
        var offered = await bed.SendAsync(new GetLibraryRestoreQuery(), Token);
        Assert.Equal(restored.Kept.Id, offered!.Id);
        Assert.Equal(LibraryTestBed.Start, offered.BackupCreatedAt);
        var undone = await bed.SendAsync(new UndoLibraryRestoreCommand(offered.Id), Token);

        Assert.True(undone.Succeeded);
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
        Assert.Equal("4 items, cover aaaa", RestoreTestBed.DescribeKept(undone.Kept!.DatabasePath));
        Assert.Null(await bed.SendAsync(new GetLibraryRestoreQuery(), Token));

        // The kept data can be restored like a backup.
        var again = await bed.RestoreAsync(undone.Kept.DatabasePath);
        Assert.True(again.Succeeded);
        Assert.Equal("4 items, cover aaaa", await bed.DescribeAsync());
    }

    [Fact]
    public async Task Restore_ADatabaseCopy_LeavesTheCoversOfTheLibrary()
    {
        var backup = await bed.BackUpAsync("db");

        var restored = await bed.RestoreAsync(backup);

        Assert.True(restored.Succeeded);
        Assert.Equal("3 items, cover bbbb", await bed.DescribeAsync());
        Assert.Equal(RestoreTestBed.After, RestoreTestBed.DescribeKept(restored.Kept!.DatabasePath));
        Assert.True(File.Exists(backup));
    }

    [Fact]
    public async Task Restore_Thumbnails_AddsOnlyTheMissingOnes()
    {
        var present = Path.Combine(bed.Layout.ThumbnailsDirectory, "a7", "0192f0c1-2345-7000-8000-0000000000a7-256.webp");
        var missing = Path.Combine(bed.Layout.ThumbnailsDirectory, "a8", "0192f0c1-2345-7000-8000-0000000000a8-256.webp");
        foreach (var path in new[] { present, missing })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "backup", Token);
        }

        var backup = await bed.Backups.WriteAsync(bed.Session.Current!, new LibraryBackupOptions(bed.Temporary.Combine("b"), IncludeThumbnails: true, false, []), null, Token);
        await File.WriteAllTextAsync(present, "newer", Token);
        File.Delete(missing);

        Assert.True((await bed.RestoreAsync(backup.Path)).Succeeded);

        Assert.Equal("newer", await File.ReadAllTextAsync(present, Token));
        Assert.Equal("backup", await File.ReadAllTextAsync(missing, Token));
    }

    [Fact]
    public async Task Restore_AnOlderSchema_UpdatesIt_AndKeepsTheUpdatesCopy()
    {
        var backup = await bed.BackUpAsync("db");
        var older = bed.Temporary.Combine("older.db");
        File.Copy(backup, older);
        await DowngradeAsync(older);

        var restored = await bed.RestoreAsync(older);

        Assert.True(restored.Succeeded);
        Assert.Equal(Library.CurrentSchemaVersion, bed.Session.Current!.Library.SchemaVersion);
        Assert.Equal("3 items, cover bbbb", await bed.DescribeAsync());
        Assert.Single(Directory.GetFiles(bed.Layout.BackupsDirectory, $"library-v{Library.CurrentSchemaVersion - 1}-*.db"));
    }

    [Theory]
    [InlineData("missing", RestoreFromBackupFailure.BackupMissing)]
    [InlineData("text", RestoreFromBackupFailure.NotABackup)]
    [InlineData("other database", RestoreFromBackupFailure.NotABackup)]
    [InlineData("this library", RestoreFromBackupFailure.BackupNotReadable)]
    [InlineData("package", RestoreFromBackupFailure.MetadataPackage)]
    [InlineData("cut mfcbackup", RestoreFromBackupFailure.BackupDamaged)]
    [InlineData("damaged mfcbackup", RestoreFromBackupFailure.BackupDamaged)]
    [InlineData("damaged db", RestoreFromBackupFailure.BackupDamaged)]
    [InlineData("newer db", RestoreFromBackupFailure.NewerVersion)]
    [InlineData("other library", RestoreFromBackupFailure.OtherLibrary)]
    [InlineData("in use", RestoreFromBackupFailure.BackupNotReadable)]
    public async Task Restore_AFileThatCantBeRestored_SaysWhy_AndNeverClosesTheLibrary(string kind, RestoreFromBackupFailure expected)
    {
        var open = bed.Session.Current;
        var backup = await bed.BackUpAsync();
        var path = await MakeAsync(kind, backup);
        await using var held = kind == "in use" ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None) : null;

        var result = await bed.RestoreAsync(path);

        Assert.Equal(expected, result.Failure);
        Assert.Equal(kind == "other library" ? "Archive" : null, result.OtherLibraryName);
        await AssertUntouchedAsync(open);
    }

    [Fact]
    public async Task Restore_TooLittleRoom_SaysHowMuchIsMissing()
    {
        var open = bed.Session.Current;
        var backup = await bed.BackUpAsync();
        var required = (await bed.Files.InspectAsync(backup, bed.Layout, cancellationToken: Token)).RequiredBytes;
        Assert.True(required > 0);
        bed.Files.FreeSpace = _ => required - 100;

        var result = await bed.RestoreAsync(backup);

        Assert.Equal(RestoreFromBackupFailure.NoSpace, result.Failure);
        Assert.Equal(100, result.MissingBytes);
        await AssertUntouchedAsync(open);

        bed.Files.FreeSpace = _ => required;
        Assert.True((await bed.RestoreAsync(backup)).Succeeded);
    }

    [Fact]
    public async Task RestoreDatabase_ABackupThatCantBeReadNow_IsntCalledDamaged()
    {
        var open = bed.Session.Current;
        var backup = await bed.BackUpAsync("db");
        await using (new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(RestoreLibraryFailure.BackupNotReadable, (await bed.SendAsync(new RestoreDatabaseCommand(backup, IsDamaged: true), Token)).Failure);
        }

        await AssertUntouchedAsync(open, [Path.GetFileName(backup)]);
    }

    [Fact]
    public async Task Inspect_ADatabaseThatCantBeReadNow_IsntCalledDamaged()
    {
        var path = bed.Temporary.Combine("held.db");
        File.Copy(await bed.BackUpAsync("db"), path);
        await ExecuteAsync(path, "PRAGMA journal_mode = WAL");
        await using (new FileStream(path + "-wal", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(RestoreSourceState.NotReadable, (await bed.Files.InspectAsync(path, bed.Layout, cancellationToken: Token)).State);
            Assert.Equal(RestoreFromBackupFailure.BackupNotReadable, (await bed.RestoreAsync(path)).Failure);
        }

        File.Delete(path + "-wal");
        Assert.Equal(RestoreSourceState.Ok, (await bed.Files.InspectAsync(path, bed.Layout, cancellationToken: Token)).State);
    }

    [Theory]
    [InlineData("mfcbackup", 0x15)] // ERROR_NOT_READY, and the backup can't be opened any more.
    [InlineData("db", 0x15)]
    [InlineData("mfcbackup", 0x17)] // ERROR_CRC: only a part can't be read.
    [InlineData("db", 0x17)]
    public async Task Restore_TheBackupsDriveFailsWhileUnpacking_SaysItCantBeRead(string kind, int error)
    {
        var open = bed.Session.Current;
        var backup = await bed.BackUpAsync(kind);
        bed.Files.CanRead = _ => error != 0x15;

        var result = await bed.RestoreAsync(backup, step =>
        {
            if (step is { Stage: RestoreLibraryStage.Unpacking, Fraction: > 0 })
            {
                throw new IOException("The drive is gone.", unchecked((int)0x80070000) | error);
            }
        });

        Assert.Equal(RestoreFromBackupFailure.BackupNotReadable, result.Failure);
        await AssertUntouchedAsync(open, kind == "db" ? [Path.GetFileName(backup)] : []);
    }

    // MFC-365: else the backup's older data would be offered as the library's newest backup.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_OpeningFailsAfterTheUpdate_LeavesNoCopyOfTheBackup(bool databaseOnly)
    {
        var older = bed.Temporary.Combine("older.db");
        File.Copy(await bed.BackUpAsync("db"), older);
        await DowngradeAsync(older);
        var before = bed.BackupFolderNames();
        var updated = false;
        bed.BeforeOpen = async () =>
        {
            if (!updated)
            {
                await (await bed.Bed.Store.OpenAsync(bed.Layout.RootDirectory, null, Token)).DisposeAsync();
                updated = bed.BackupFolderNames().Any(name => name.StartsWith($"library-v{Library.CurrentSchemaVersion - 1}-", StringComparison.Ordinal));
                throw new IOException("It doesn't open.");
            }
        };

        if (databaseOnly)
        {
            Assert.Equal(RestoreLibraryFailure.OpenFailed, (await bed.SendAsync(new RestoreDatabaseCommand(older, IsDamaged: true), Token)).Failure);
        }
        else
        {
            Assert.Equal(RestoreFromBackupFailure.OpenFailed, (await bed.RestoreAsync(older)).Failure);
        }

        Assert.True(updated);
        Assert.Equal(before, bed.BackupFolderNames());
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
    }

    [Theory]
    [InlineData("mfcbackup")]
    [InlineData("db")]
    public async Task Restore_TheDiskFillsUpWhileUnpacking_ChangesNothing(string kind)
    {
        var open = bed.Session.Current;
        var backup = await bed.BackUpAsync(kind);

        var result = await bed.RestoreAsync(backup, step =>
        {
            if (step is { Stage: RestoreLibraryStage.Unpacking, Fraction: > 0 })
            {
                throw DiskFull();
            }
        });

        Assert.Equal(RestoreFromBackupFailure.NoSpace, result.Failure);
        await AssertUntouchedAsync(open, kind == "db" ? [Path.GetFileName(backup)] : []);
    }

    [Theory]
    [InlineData("mfcbackup", false)]
    [InlineData("mfcbackup", true)]
    [InlineData("db", false)]
    [InlineData("db", true)]
    public async Task Restore_CancelledWhileUnpacking_ChangesNothing(string kind, bool atTheEnd)
    {
        var open = bed.Session.Current;
        var backup = await bed.BackUpAsync(kind);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bed.RestoreUntilAsync(
            backup,
            step =>
            {
                if (step.Stage == RestoreLibraryStage.Unpacking && (!atTheEnd || step.Fraction > 0.5))
                {
                    cancel.Cancel();
                }
            },
            cancel.Token));

        await AssertUntouchedAsync(open, kind == "db" ? [Path.GetFileName(backup)] : []);
    }

    [Theory]
    [InlineData(RestoreLibraryStage.Closing)]
    [InlineData(RestoreLibraryStage.Replacing)]
    [InlineData(RestoreLibraryStage.Opening)]
    public async Task Restore_CancelledOrProgressFailsAfterTheLastMoment_RunsToTheEnd(RestoreLibraryStage stage)
    {
        var backup = await bed.BackUpAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var result = await bed.RestoreUntilAsync(
            backup,
            step =>
            {
                if (step.Stage == stage)
                {
                    cancel.Cancel();
                    throw new InvalidOperationException("The window is gone.");
                }
            },
            cancel.Token);

        Assert.True(result.Succeeded);
        Assert.Equal(RestoreTestBed.Before, await bed.DescribeAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replace_AStepFails_TheLibraryIsOpenAsItWas(bool undo)
    {
        var backup = await bed.BackUpAsync();
        var last = undo ? (await bed.RestoreAsync(backup)).Kept : null;
        var before = await bed.DescribeAsync();

        // Every step up to the one that ends without a failure.
        for (var failAt = 1; ; failAt++)
        {
            var step = 0;
            bed.Files.BeforeStep = () =>
            {
                if (++step == failAt)
                {
                    throw DiskFull();
                }
            };
            var result = undo ? await bed.SendAsync(new UndoLibraryRestoreCommand(last!.Id), Token) : await bed.RestoreAsync(backup);
            if (result.Succeeded)
            {
                Assert.True(failAt > 4, "It has at least four steps.");
                Assert.Equal(undo ? RestoreTestBed.After : RestoreTestBed.Before, await bed.DescribeAsync());
                return;
            }

            Assert.Equal(RestoreFromBackupFailure.NotReplaced, result.Failure);
            Assert.Equal(before, await bed.DescribeAsync());
            await bed.Cleanup.Running;
            Assert.Equal(undo ? [last!.Id] : [], bed.BackupFolderNames());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replace_TheAppIsKilledAtAStep_TheNextOpenHasTheOldLibrary(bool undo)
    {
        var backup = await bed.BackUpAsync();
        var last = undo ? (await bed.RestoreAsync(backup)).Kept : null;
        var before = await bed.DescribeAsync();
        await bed.Session.SetCurrentAsync(null);
        for (var killAt = 1; ; killAt++)
        {
            var prepared = undo ? null : await bed.Files.PrepareAsync(backup, bed.Layout, bed.Bed.Folder.LibraryId, [], cancellationToken: Token);
            var step = 0;
            bed.Files.BeforeStep = () =>
            {
                if (++step == killAt)
                {
                    throw new KilledException();
                }
            };
            var killed = await Record.ExceptionAsync(() => undo ? bed.Files.UndoAsync(bed.Layout, last!) : bed.Files.ReplaceAsync(prepared!));
            if (killed is null)
            {
                Assert.True(killAt > 4, "It has at least four steps.");
                return;
            }

            Assert.IsType<KilledException>(killed);
            Assert.True((await bed.Bed.Store.ReadIdentityAsync(bed.Layout.RootDirectory, Token)) is not null);
            Assert.True((await bed.SendAsync(new OpenLibraryCommand(bed.Layout.RootDirectory), Token)).Succeeded);
            Assert.Equal(before, await bed.DescribeAsync());
            await bed.Cleanup.Running;
            Assert.Equal(undo ? [last!.Id] : [], bed.BackupFolderNames());
            await bed.Session.SetCurrentAsync(null);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replace_TheNewDataDoesntOpen_PutsTheOldBack(bool undo)
    {
        var backup = await bed.BackUpAsync();
        var last = undo ? (await bed.RestoreAsync(backup)).Kept : null;
        var before = await bed.DescribeAsync();
        FailToOpen(times: 1);

        var result = undo ? await bed.SendAsync(new UndoLibraryRestoreCommand(last!.Id), Token) : await bed.RestoreAsync(backup);

        Assert.Equal(RestoreFromBackupFailure.OpenFailed, result.Failure);
        Assert.Equal(before, await bed.DescribeAsync());
        await bed.Cleanup.Running;
        Assert.Equal(undo ? [last!.Id] : [], bed.BackupFolderNames());

        // A failed undo can be tried again.
        if (undo)
        {
            Assert.True((await bed.SendAsync(new UndoLibraryRestoreCommand(last!.Id), Token)).Succeeded);
            Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
        }
    }

    [Fact]
    public async Task Replace_NothingOpensAnyMore_NamesTheOldDatabase()
    {
        var backup = await bed.BackUpAsync();
        FailToOpen(times: 2);

        var result = await bed.RestoreAsync(backup);

        Assert.Equal(RestoreFromBackupFailure.NotPutBack, result.Failure);
        Assert.Null(bed.Session.Current);
        Assert.Equal(RestoreTestBed.After, RestoreTestBed.DescribeKept(result.DataPath!));
        Assert.True((await bed.SendAsync(new OpenLibraryCommand(bed.Layout.RootDirectory), Token)).Succeeded);
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
    }

    [Fact]
    public async Task Replace_TheOldDataCantBePutBack_NamesWhereItIs_AndTheNextOpenHasIt()
    {
        var backup = await bed.BackUpAsync();
        FailToOpen(times: 1, () => bed.Files.BeforeStep = FailFromStep(3));

        var result = await bed.RestoreAsync(backup);

        Assert.Equal(RestoreFromBackupFailure.NotPutBack, result.Failure);
        Assert.StartsWith("5 items", RestoreTestBed.DescribeKept(result.DataPath!), StringComparison.Ordinal);
        bed.Files.BeforeStep = null;
        Assert.True((await bed.SendAsync(new OpenLibraryCommand(bed.Layout.RootDirectory), Token)).Succeeded);
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
    }

    [Fact]
    public async Task Replace_NeitherReplacedNorTurnedBack_NamesTheOldDatabase_NotTheBackupsOne()
    {
        var backup = await bed.BackUpAsync();

        // The database is swapped, the covers aren't, nothing can be moved back, and the library doesn't open.
        bed.Files.BeforeStep = FailFromStep(3);
        FailToOpen(times: 1);

        var result = await bed.RestoreAsync(backup);

        Assert.Equal(RestoreFromBackupFailure.NotPutBack, result.Failure);
        Assert.StartsWith("5 items", RestoreTestBed.DescribeKept(result.DataPath!), StringComparison.Ordinal);
        bed.Files.BeforeStep = null;
        Assert.True((await bed.SendAsync(new OpenLibraryCommand(bed.Layout.RootDirectory), Token)).Succeeded);
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreDatabase_OpeningThrows_PutsTheOldDatabaseBack(bool isDamaged)
    {
        var backup = await bed.BackUpAsync("db");
        FailToOpen(times: 1);

        var result = await bed.SendAsync(new RestoreDatabaseCommand(backup, isDamaged), Token);

        Assert.Equal(RestoreLibraryFailure.OpenFailed, result.Failure);
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
        await bed.Cleanup.Running;
        Assert.Equal([Path.GetFileName(backup)], bed.BackupFolderNames());
    }

    [Fact]
    public async Task Undo_IsOfferedFor14Days()
    {
        var kept = (await bed.RestoreAsync(await bed.BackUpAsync())).Kept!;
        bed.Bed.Clock.Advance(LibraryRestorer.UndoPeriod - TimeSpan.FromMilliseconds(1));
        Assert.NotNull(await bed.SendAsync(new GetLibraryRestoreQuery(), Token));

        bed.Bed.Clock.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Null(await bed.SendAsync(new GetLibraryRestoreQuery(), Token));
        Assert.Equal(RestoreFromBackupFailure.UndoExpired, (await bed.SendAsync(new UndoLibraryRestoreCommand(kept.Id), Token)).Failure);
        Assert.Equal(RestoreTestBed.Before, await bed.DescribeAsync());
    }

    [Fact]
    public async Task Undo_OnlyTheLastRestore_AndThenTheOneBefore()
    {
        var backup = await bed.BackUpAsync();
        var first = (await bed.RestoreAsync(backup)).Kept!;
        await bed.AddItemsAsync(20, 1);
        bed.Bed.Clock.Advance(TimeSpan.FromHours(1));
        var second = (await bed.RestoreAsync(backup)).Kept!;

        Assert.Equal(RestoreFromBackupFailure.UndoExpired, (await bed.SendAsync(new UndoLibraryRestoreCommand(first.Id), Token)).Failure);
        Assert.True((await bed.SendAsync(new UndoLibraryRestoreCommand(second.Id), Token)).Succeeded);
        Assert.Equal("4 items, cover aaaa", await bed.DescribeAsync());
        Assert.Equal(first.Id, (await bed.SendAsync(new GetLibraryRestoreQuery(), Token))!.Id);
        Assert.True((await bed.SendAsync(new UndoLibraryRestoreCommand(first.Id), Token)).Succeeded);
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
    }

    [Fact]
    public async Task Restore_ADatabaseTooLargeForFat32_IsRefusedBeforeUnpacking()
    {
        var open = bed.Session.Current;
        var backup = await bed.BackUpAsync("db");
        Assert.Equal((1L << 32) - 1, bed.Files.MaxFat32FileBytes);
        bed.Files.MaxFat32FileBytes = new FileInfo(backup).Length - 1;
        bed.Files.FileSystem = _ => "FAT32";

        Assert.Equal(RestoreFromBackupFailure.FileTooLarge, (await bed.RestoreAsync(backup)).Failure);
        await AssertUntouchedAsync(open, [Path.GetFileName(backup)]);

        bed.Files.FileSystem = _ => "NTFS";
        Assert.True((await bed.RestoreAsync(backup)).Succeeded);
    }

    private static IOException DiskFull() => new("There is not enough space on the disk.", unchecked((int)0x80070070));

    private static Action FailFromStep(int step)
    {
        var count = 0;
        return () =>
        {
            if (++count >= step)
            {
                throw new IOException("The drive is gone.");
            }
        };
    }

    private static async Task DowngradeAsync(string database)
    {
        var connections = new LibraryConnectionFactory(database);
        await using (var db = await connections.CreateContextAsync(cancellationToken: Token))
        {
            var target = db.Database.GetMigrations().ElementAt(Library.CurrentSchemaVersion - 2);
            await db.GetService<IMigrator>().MigrateAsync(target, cancellationToken: Token);
        }

        connections.Close();
    }

    private static async Task ExecuteAsync(string database, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The tests' own SQL.
        command.CommandText = sql;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(Token);
    }

    // Overwrites the middle of the file, where a page or packed data is.
    private static async Task DamageAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Write);
        stream.Position = stream.Length / 2;
        await stream.WriteAsync(Enumerable.Repeat((byte)0xA5, 8192).ToArray(), Token);
    }

    private void FailToOpen(int times, Action? onFailure = null) => bed.BeforeOpen = () =>
    {
        if (times-- <= 0)
        {
            return Task.CompletedTask;
        }

        onFailure?.Invoke();
        throw new IOException("It doesn't open.");
    };

    private async Task<string> MakeAsync(string kind, string backup)
    {
        var path = bed.Temporary.Combine("made.file");
        switch (kind)
        {
            case "missing":
                return bed.Temporary.Combine("nothing.mfcbackup");
            case "text":
                await File.WriteAllTextAsync(path, new string('x', 500), Token);
                return path;
            case "this library":
                return bed.Layout.DatabasePath;
            case "other database":
                await ExecuteAsync(path, "CREATE TABLE a (b)");
                return path;
            case "package":
                await ExecuteAsync(path, $"PRAGMA application_id = {LibraryPackageFormat.ApplicationId}; CREATE TABLE a (b)");
                return path;
            case "cut mfcbackup":
                await File.WriteAllBytesAsync(path, (await File.ReadAllBytesAsync(backup, Token))[..5000], Token);
                return path;
            case "damaged mfcbackup":
                File.Copy(backup, path);
                await DamageAsync(path);
                return path;
            case "other library":
                await using (var other = await bed.Bed.Store.CreateAsync(bed.Temporary.Path, "Archive", Token))
                {
                    await other.Maintenance.BackupAsync(path, Token);
                }

                return path;
            case "in use":
                return backup;
            default:
                await bed.Session.Current!.Maintenance.BackupAsync(path, Token);
                if (kind == "newer db")
                {
                    await ExecuteAsync(path, $"INSERT INTO \"{LibraryDbContext.SchemaVersionTable}\" VALUES ('99990101000000_Future', '99.0')");
                }
                else
                {
                    await DamageAsync(path);
                }

                return path;
        }
    }

    private async Task AssertUntouchedAsync(IOpenLibrary? open, string[]? backups = null)
    {
        Assert.Same(open, bed.Session.Current);
        Assert.Equal(RestoreTestBed.After, await bed.DescribeAsync());
        Assert.Equal(backups ?? [], bed.BackupFolderNames());
    }

    private sealed class KilledException : Exception;
}
