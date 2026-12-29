using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryBackups;

/// <summary>
/// Automatic backups of a real library and the pruning of a mixed folder (MFC-368).
/// </summary>
public sealed class AutomaticBackupPruningFilesTests : IAsyncLifetime
{
    private readonly ManualClock clock = new(LibraryTestBed.Start);
    private readonly TemporaryFolder temporary = new();
    private TestSession session = null!;
    private LibraryTestBed bed = null!;
    private LibraryBackupFiles files = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Folder => temporary.Combine("backups");

    private Id<Library> LibraryId => bed.Library.Library.Id;

    public async ValueTask InitializeAsync()
    {
        bed = await LibraryTestBed.CreateAsync();
        files = new LibraryBackupFiles(bed.Store, clock, NullLogger<LibraryBackupFiles>.Instance);
        session = new TestSession(bed.Library);
    }

    public async ValueTask DisposeAsync()
    {
        await bed.DisposeAsync();
        temporary.Dispose();
    }

    [Fact]
    public async Task BackUp_InAMixedFolder_DeletesOnlyThisLibrarysOlderAutomaticBackups()
    {
        var first = await BackUpAsync();
        var manual = await files.WriteAsync(bed.Library, new LibraryBackupOptions(Folder, false, IsAutomatic: false, []), null, Token);
        var old = first.Info with { CreatedAt = first.Info.CreatedAt.AddDays(-30) };

        // The names say the opposite of what the files are.
        Make("mine by hand.mfcbackup", old);
        string[] stay =
        [
            manual.Path,
            Make("test 2020-01-01 0000 auto.mfcbackup", old with { IsAutomatic = false }),
            Make("other library auto.mfcbackup", old with { LibraryId = Id<Library>.New() }),
            Make("newer format auto.mfcbackup", old with { FormatVersion = LibraryBackupFormat.Version + 1 }),
            Make("newer schema auto.mfcbackup", old with { SchemaVersion = Library.CurrentSchemaVersion + 1 }),
            temporary.Combine("backups", "cut auto.mfcbackup"),
            temporary.Combine("backups", "text auto.mfcbackup"),
            temporary.Combine("backups", "notes.txt"),
        ];
        await File.WriteAllBytesAsync(stay[5], (await File.ReadAllBytesAsync(first.Path, Token))[..3000], Token);
        await File.WriteAllTextAsync(stay[6], "not a backup, but long enough to have a header", Token);
        await File.WriteAllTextAsync(stay[7], "notes", Token);
        clock.Advance(TimeSpan.FromDays(1));

        var second = await BackUpAsync();

        Assert.Equal([.. stay.Append(first.Path).Append(second.Path).Order(StringComparer.Ordinal)], Directory.GetFiles(Folder).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task BackUp_FileInUse_Stays_AndGoesTheNextTime()
    {
        var first = await BackUpAsync(keepLast: 1);
        clock.Advance(TimeSpan.FromDays(1));
        LibraryBackupFile second;
        await using (new FileStream(first.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            second = await BackUpAsync(keepLast: 1);
            Assert.True(File.Exists(first.Path));
        }

        clock.Advance(TimeSpan.FromDays(1));
        var third = await BackUpAsync(keepLast: 1);

        Assert.Equal([third.Path], Directory.GetFiles(Folder));
        Assert.False(File.Exists(second.Path));
    }

    [Fact]
    public async Task Delete_LooksInTheFileAgain_AndKeepsWhatIsntAnAutomaticBackupOfTheLibrary()
    {
        var info = (await BackUpAsync()).Info;
        string[] paths =
        [
            Make("manual.mfcbackup", info with { IsAutomatic = false }),
            Make("foreign.mfcbackup", info with { LibraryId = Id<Library>.New() }),
            Make("newer.mfcbackup", info with { FormatVersion = LibraryBackupFormat.Version + 1 }),
            Make("protected.mfcbackup", info),
        ];
        File.SetAttributes(paths[3], FileAttributes.ReadOnly);

        foreach (var path in paths)
        {
            Assert.False(await files.DeleteAutomaticAsync(path, LibraryId, Token));
            Assert.True(File.Exists(path));
        }

        File.SetAttributes(paths[3], FileAttributes.Normal);
        Assert.True(await files.DeleteAutomaticAsync(paths[3], LibraryId, Token));
        Assert.False(File.Exists(paths[3]));
        Assert.False(await files.DeleteAutomaticAsync(paths[3], LibraryId, Token));
    }

    [Fact]
    public async Task IsDriveConnected_LooksAtTheDriveOnly()
    {
        var missing = Enumerable.Range('D', 23).Select(letter => (char)letter + @":\").First(root => !Directory.Exists(root));

        Assert.True(await files.IsDriveConnectedAsync(temporary.Combine("nowhere", "deeper"), Token));
        Assert.False(await files.IsDriveConnectedAsync(missing + "Backups", Token));
    }

    private string Make(string name, LibraryBackupInfo info)
    {
        var path = Path.Combine(Folder, name);
        LibraryBackupFilesTests.WriteArchive(path, info);
        return path;
    }

    private async Task<LibraryBackupFile> BackUpAsync(int keepLast = 2)
    {
        var handler = new BackUpLibraryCommandHandler(
            session,
            files,
            new LibraryWorkRegistry(),
            new AutomaticBackupPruner(files, new RestoreChoice(), NullLogger<AutomaticBackupPruner>.Instance),
            new RunningBackups(),
            NullLogger<BackUpLibraryCommandHandler>.Instance);
        var result = await handler.Handle(new BackUpLibraryCommand(Folder, IsAutomatic: true, KeepLast: keepLast), Token);
        return result.Backup!;
    }
}
