using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Testing.Libraries;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.Libraries;

/// <summary>
/// Which backups are deleted after an automatic one (D1019, MFC-368). The real files are in the Infrastructure tests.
/// </summary>
public sealed class AutomaticBackupPruningTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 3, 31, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeLibrarySession session = new();
    private readonly FakeBackupFiles files = new();
    private readonly RestoreChoice choice = new();
    private Id<Library> id;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Folder => Path.GetFullPath("backups");

    public async ValueTask InitializeAsync()
    {
        var library = new FakeOpenLibrary(LibraryLayout.For(Path.GetTempPath(), "backup"), "backup");
        id = library.Library.Id;
        await session.SetCurrentAsync(library);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Prune_KeepsTheNewestWithTheOneJustMade_AndTriesTheRestPastALockedOne()
    {
        var made = Backup("made", 0);
        files.Listed = [made, Backup("a", 1), Backup("b", 2), Backup("c", 3), Backup("d", 4)];
        files.Locked.Add(PathOf("c"));

        var deleted = await PruneAsync(made, 3);

        Assert.Equal([PathOf("c"), PathOf("d")], files.Deleted);
        Assert.Equal(1, deleted);
        Assert.Equal((Folder, id), files.ListedFor);
    }

    [Fact]
    public async Task Prune_NeitherCountsNorDeletes_ManualForeignAndNewerBackups()
    {
        var made = Backup("made", 0);
        var info = made.Info with { CreatedAt = Now.AddDays(-9) };
        files.Listed =
        [
            made,
            Backup("old", 1),
            new(PathOf("manual"), 1, info with { IsAutomatic = false }),
            new(PathOf("foreign"), 1, info with { LibraryId = Id<Library>.New() }),
            new(PathOf("format"), 1, info with { FormatVersion = LibraryBackupFormat.Version + 1 }),
            new(PathOf("schema"), 1, info with { SchemaVersion = Library.CurrentSchemaVersion + 1 }),
        ];

        await PruneAsync(made, 2);
        Assert.Empty(files.Deleted);
        await PruneAsync(made, 1);
        Assert.Equal([PathOf("old")], files.Deleted);
    }

    [Fact]
    public async Task Prune_BackupsDatedInTheFuture_StayAndTakeNoPlace()
    {
        var made = Backup("made", 0);
        files.Listed = [Backup("year", -400), Backup("two days", -2), Backup("day", -1), made, Backup("a", 1), Backup("b", 2)];

        await PruneAsync(made, 3);

        Assert.Equal([PathOf("b")], files.Deleted);
    }

    [Fact]
    public async Task Prune_WhileARestoreWindowIsOpen_WaitsForTheNextBackup()
    {
        var made = Backup("made", 0);
        files.Listed = [made, Backup("a", 1)];
        using (choice.Begin())
        {
            Assert.Equal(0, await PruneAsync(made, 1));
        }

        Assert.Empty(files.Deleted);
        Assert.Equal(1, await PruneAsync(made, 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Prune_FolderGoneOrWithoutTheNewBackup_DeletesNothing(bool folderFound)
    {
        files.Listed = folderFound ? [Backup("a", 1), Backup("b", 2)] : null;

        Assert.Equal(0, await PruneAsync(Backup("made", 0), 1));
        Assert.Empty(files.Deleted);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    [InlineData(1000, 50)]
    public async Task Prune_NumberOutsideTheLimits_UsesTheNearest(int keepLast, int kept)
    {
        var made = Backup("made", 0);
        files.Listed = [made, .. Enumerable.Range(1, 59).Select(day => Backup($"b{day}", day))];

        Assert.Equal(60 - kept, await PruneAsync(made, keepLast));
    }

    [Theory]
    [InlineData(true, 1, 1)]
    [InlineData(true, null, 0)]
    [InlineData(false, 1, 0)]
    public async Task BackUp_PrunesOnlyAfterAnAutomaticOneWithANumber(bool automatic, int? keepLast, int deleted)
    {
        ListWithTheWritten();

        Assert.True((await BackUpAsync(automatic, keepLast)).Succeeded);

        Assert.Equal(deleted, files.Deleted.Count);
    }

    [Fact]
    public async Task BackUp_ThatFails_DeletesNothing()
    {
        ListWithTheWritten();
        files.Failure = new LibraryBackupException(LibraryBackupProblem.NoSpace, "full");

        Assert.False((await BackUpAsync(true, 1)).Succeeded);

        Assert.Empty(files.Deleted);
    }

    [Fact]
    public async Task BackUp_WhenPruningFails_IsStillMade()
    {
        files.ListFailure = new InvalidOperationException("boom");

        Assert.True((await BackUpAsync(true, 1)).Succeeded);
    }

    private static string PathOf(string name) => Path.Combine(Folder, name + ".mfcbackup");

    private void ListWithTheWritten()
    {
        files.WrittenPath = PathOf("made");
        files.WrittenAt = Now;
        files.Listed = [Backup("made", 0), Backup("a", 1)];
    }

    private LibraryBackupFile Backup(string name, int daysAgo) =>
        new(PathOf(name), 1, new LibraryBackupInfo(LibraryBackupFormat.Version, id, "backup", Now.AddDays(-daysAgo), "1", Library.CurrentSchemaVersion, 0, 0, IsAutomatic: true, HasThumbnails: false));

    private Task<int> PruneAsync(LibraryBackupFile made, int keepLast) => Pruner().PruneAsync(made, keepLast, Token);

    private AutomaticBackupPruner Pruner() => new(files, choice, NullLogger<AutomaticBackupPruner>.Instance);

    private Task<BackUpLibraryResult> BackUpAsync(bool automatic, int? keepLast) =>
        new BackUpLibraryCommandHandler(session, files, new LibraryWorkRegistry(), Pruner(), new RunningBackups(), NullLogger<BackUpLibraryCommandHandler>.Instance)
            .Handle(new BackUpLibraryCommand(Folder, IsAutomatic: automatic, KeepLast: keepLast), Token);
}
