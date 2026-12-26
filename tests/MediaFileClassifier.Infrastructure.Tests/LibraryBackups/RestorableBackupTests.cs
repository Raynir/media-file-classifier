using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.LibraryPackages;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using static MediaFileClassifier.Infrastructure.Tests.LibraryBackups.RestoreTestFiles;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryBackups;

/// <summary>
/// What the restore window shows before a restore (MFC-365): the list of backups, and the check of the picked one.
/// </summary>
[Collection(PackageResolveLockCollection.Name)]
public sealed class RestorableBackupTests : IAsyncLifetime
{
    private RestoreTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await RestoreTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task Check_ABackupOfTheOpenLibrary_SaysWhatItHoldsAndNeeds()
    {
        var backup = await bed.BackUpAsync();
        var parts = new List<double>();

        var check = await bed.SendAsync(new CheckLibraryBackupQuery(backup, new Progress(parts.Add)), Token);

        Assert.Equal(RestoreSourceState.Ok, check.State);
        Assert.True(check.IsOpenLibrary);
        Assert.False(check.NeedsUpdate);
        Assert.Equal((bed.Session.Current!.Library.Id, "test", LibraryTestBed.Start, 3), (check.LibraryId, check.LibraryName, check.CreatedAt, check.ItemCount));
        Assert.True(check.RequiredBytes > 0);
        Assert.Null(check.MissingBytes);
        Assert.Null(check.ExistingLibraryDirectory);
        Assert.NotEmpty(parts);

        bed.Files.FreeSpace = _ => check.RequiredBytes - 100;
        Assert.Equal(100, (await bed.SendAsync(new CheckLibraryBackupQuery(backup), Token)).MissingBytes);
        bed.Files.FreeSpace = _ => null;
        Assert.Null((await bed.SendAsync(new CheckLibraryBackupQuery(backup), Token)).MissingBytes);
    }

    [Fact]
    public async Task Check_ABackupOfAnotherLibrary_IsntMeasuredForTheOpenOne()
    {
        var (backup, copy) = await bed.BackUpArchiveAsync();
        bed.Files.FreeSpace = _ => 0;

        var check = await bed.SendAsync(new CheckLibraryBackupQuery(backup), Token);

        Assert.Equal((RestoreSourceState.Ok, false, "Archive", 2), (check.State, check.IsOpenLibrary, check.LibraryName, check.ItemCount));
        Assert.True(check.RequiredBytes > 0);
        Assert.Null(check.MissingBytes);

        // The app's own copies don't say how many items they have.
        var own = await bed.SendAsync(new CheckLibraryBackupQuery(copy), Token);
        Assert.Equal((RestoreSourceState.Ok, "Archive", null), (own.State, own.LibraryName, own.ItemCount));
    }

    [Theory]
    [InlineData("missing", RestoreSourceState.NotReadable)]
    [InlineData("in use", RestoreSourceState.NotReadable)]
    [InlineData("this library", RestoreSourceState.NotReadable)]
    [InlineData("text", RestoreSourceState.NotABackup)]
    [InlineData("package", RestoreSourceState.MetadataPackage)]
    [InlineData("damaged mfcbackup", RestoreSourceState.Damaged)]
    [InlineData("damaged db", RestoreSourceState.Damaged)]
    [InlineData("newer db", RestoreSourceState.NewerVersion)]
    public async Task Check_AFileThatCantBeRestored_SaysWhy(string kind, RestoreSourceState expected)
    {
        var path = await MakeAsync(bed, kind, await bed.BackUpAsync());
        await using var held = kind == "in use" ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None) : null;

        Assert.Equal(expected, (await bed.SendAsync(new CheckLibraryBackupQuery(path), Token)).State);
    }

    [Fact]
    public async Task Check_ACopyInWalMode_LeavesNothingNextToIt()
    {
        var folder = Directory.CreateDirectory(bed.Temporary.Combine("wal")).FullName;
        var path = Path.Combine(folder, "library.db");
        File.Copy(await bed.BackUpAsync("db"), path);
        await ExecuteAsync(path, "PRAGMA journal_mode = WAL");
        Assert.Single(Directory.GetFiles(folder));

        Assert.Equal(RestoreSourceState.Ok, (await bed.SendAsync(new CheckLibraryBackupQuery(path), Token)).State);

        Assert.Single(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task Check_Cancelled_Throws()
    {
        var backup = await bed.BackUpAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => bed.SendAsync(new CheckLibraryBackupQuery(backup, new Progress(_ => cancel.Cancel())), cancel.Token));
    }

    [Fact]
    public async Task List_HasTheFilesOfThisLibrary_TheAppsCopies_AndWhatRestoresReplaced()
    {
        var library = bed.Session.Current!;
        await bed.BackUpArchiveAsync();
        await WriteBackupAsync(isAutomatic: false);
        bed.Bed.Clock.Advance(TimeSpan.FromHours(1));
        await WriteBackupAsync(isAutomatic: true);
        await bed.Cleanup.Running;
        Directory.CreateDirectory(library.Layout.BackupsDirectory);
        Directory.CreateDirectory(library.Layout.ImportsDirectory);
        var older = Library.CurrentSchemaVersion - 1;
        AddCopy($"library-v{older}-20260101-000000-000.db");
        AddCopy($"library-v{older}-20260102-000000-000.db");
        AddCopy($"library-v{Library.CurrentSchemaVersion}-20260103-000000-000.db");
        AddCopy($"library-v{Library.CurrentSchemaVersion + 1}-20260104-000000-000.db");
        AddCopy("library-damaged-20260105-000000-000.db");
        AddCopy("library-replaced-20260106-000000-000.db");
        await File.WriteAllLinesAsync(library.Layout.PendingImportBackupsPath, [$"library-v{older}-20260102-000000-000.db"], Token);
        var kept = Path.Combine(library.Layout.BackupsDirectory, "before-restore-20260107-000000-000");
        Directory.CreateDirectory(kept);
        await File.WriteAllTextAsync(Path.Combine(kept, "library.db"), "kept", Token);

        var list = await bed.SendAsync(new GetRestorableBackupsQuery(bed.Temporary.Combine("backups")), Token);

        Assert.True(list.FolderFound);
        Assert.Equal(
            [
                (RestorableBackupKind.Automatic, 3, false),
                (RestorableBackupKind.Manual, 3, false),
                (RestorableBackupKind.BeforeRestore, null, false),
                (RestorableBackupKind.BeforeUpdate, null, true),
                (RestorableBackupKind.BeforeImport, null, false),
                (RestorableBackupKind.BeforeImport, null, false),
                (RestorableBackupKind.BeforeUpdate, null, false),
            ],
            list.Backups.Select(backup => (backup.Kind, backup.ItemCount, backup.IsNewerVersion)));
        Assert.All(list.Backups, backup => Assert.True(File.Exists(backup.Path) && backup.SizeBytes > 0));
        Assert.Equal(new DateTimeOffset(2026, 1, 7, 0, 0, 0, TimeSpan.Zero), list.Backups[2].CreatedAt);

        void AddCopy(string name) => File.WriteAllText(Path.Combine(library.Layout.BackupsDirectory, name), "copy");
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("nowhere", false)]
    public async Task List_WithoutABackupFolder_HasTheAppsCopies(string? folder, bool found)
    {
        var copy = await bed.BackUpAsync("db");

        var list = await bed.SendAsync(new GetRestorableBackupsQuery(folder is null ? null : bed.Temporary.Combine(folder)), Token);

        Assert.Equal(found, list.FolderFound);
        Assert.Equal(copy, Assert.Single(list.Backups).Path);
    }

    [Fact]
    public async Task List_NoLibraryOpen_IsEmpty()
    {
        await bed.Session.SetCurrentAsync(null);

        Assert.Empty((await bed.SendAsync(new GetRestorableBackupsQuery(bed.Temporary.Combine("backups")), Token)).Backups);
    }

    private Task WriteBackupAsync(bool isAutomatic) =>
        bed.Backups.WriteAsync(bed.Session.Current!, new LibraryBackupOptions(bed.Temporary.Combine("backups"), false, isAutomatic, []), null, Token);

    // Not Progress<T>, which reports later and on another thread.
    private sealed class Progress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
