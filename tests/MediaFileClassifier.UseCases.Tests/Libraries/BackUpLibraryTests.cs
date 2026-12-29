using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Testing.Libraries;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.GetLibraryBackupFiles;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.Libraries;

/// <summary>
/// The backup command and the list of backups (MFC-362), with a fake backup writer.
/// </summary>
public sealed class BackUpLibraryTests : IAsyncLifetime
{
    private readonly FakeLibrarySession session = new();
    private readonly LibraryWorkRegistry work = new();
    private readonly RunningBackups backups = new();
    private readonly FakeBackupFiles files = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        await session.SetCurrentAsync(new FakeOpenLibrary(LibraryLayout.For(Path.GetTempPath(), "backup"), "backup"));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task BackUp_PassesTheChoices_AndLeavesOutPackageJobs()
    {
        var result = await BackUpAsync(new BackUpLibraryCommand("folder", IncludeThumbnails: true, IsAutomatic: true));

        Assert.True(result.Succeeded);
        Assert.Null(result.Failure);
        var options = Assert.Single(files.Written);
        Assert.Equal(("folder", true, true), (options.Folder, options.IncludeThumbnails, options.IsAutomatic));
        Assert.Equal(["package.import", "package.export"], options.LeaveOutUnfinishedJobs);
    }

    [Fact]
    public async Task BackUp_NoLibraryOpen_Fails()
    {
        await session.SetCurrentAsync(null);

        Assert.Equal(BackUpLibraryFailure.NoLibrary, (await BackUpAsync(new BackUpLibraryCommand("folder"))).Failure);
        Assert.Empty(files.Written);
    }

    [Fact]
    public async Task BackUp_WhileAnotherRuns_IsRefused_AndWorksAfterwards()
    {
        files.Gate = new TaskCompletionSource();
        var first = BackUpAsync(new BackUpLibraryCommand("folder"));

        var second = await BackUpAsync(new BackUpLibraryCommand("folder"));

        Assert.Equal(BackUpLibraryFailure.AlreadyRunning, second.Failure);
        files.Gate.SetResult();
        Assert.True((await first).Succeeded);
        Assert.True((await BackUpAsync(new BackUpLibraryCommand("folder"))).Succeeded);
    }

    [Theory]
    [InlineData(LibraryBackupProblem.FolderNotFound, BackUpLibraryFailure.FolderNotFound)]
    [InlineData(LibraryBackupProblem.NotWritable, BackUpLibraryFailure.NotWritable)]
    [InlineData(LibraryBackupProblem.NoSpace, BackUpLibraryFailure.NoSpace)]
    [InlineData(LibraryBackupProblem.CheckFailed, BackUpLibraryFailure.CheckFailed)]
    [InlineData(LibraryBackupProblem.Other, BackUpLibraryFailure.Other)]
    public async Task BackUp_WriterFails_NamesTheReason_AndCanBeTriedAgain(LibraryBackupProblem problem, BackUpLibraryFailure failure)
    {
        files.Failure = new LibraryBackupException(problem, "failed") { MissingBytes = 5 };

        Assert.Equal(new BackUpLibraryResult(null, failure, 5), await BackUpAsync(new BackUpLibraryCommand("folder")));

        files.Failure = null;
        Assert.True((await BackUpAsync(new BackUpLibraryCommand("folder"))).Succeeded);
    }

    [Fact]
    public async Task BackUp_Cancelled_Throws_AndCanBeTriedAgain()
    {
        files.Failure = new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => BackUpAsync(new BackUpLibraryCommand("folder")));

        files.Failure = null;
        Assert.True((await BackUpAsync(new BackUpLibraryCommand("folder"))).Succeeded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task List_TellsAMissingFolderFromAnEmptyOne(bool found)
    {
        files.Listed = found ? [] : null;

        var id = Id<Library>.New();

        var list = await new GetLibraryBackupFilesQueryHandler(files).Handle(new GetLibraryBackupFilesQuery("folder", id), Token);

        Assert.Equal(found, list.FolderFound);
        Assert.Empty(list.Backups);
        Assert.Equal(("folder", id), files.ListedFor);
    }

    [Fact]
    public async Task BackUp_RegistersItself_AndEndsWhenTheLibraryIsAboutToClose()
    {
        files.Gate = new TaskCompletionSource();
        var library = session.Current!;
        var backup = BackUpAsync(new BackUpLibraryCommand("folder"));
        Assert.Equal([LibraryWorkKind.Backup], work.GetRunning(library));

        using var stopped = await work.StopAsync(library);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => backup);
        Assert.Empty(work.GetRunning(library));
    }

    private Task<BackUpLibraryResult> BackUpAsync(BackUpLibraryCommand command) =>
        new BackUpLibraryCommandHandler(
            session,
            files,
            work,
            new AutomaticBackupPruner(files, new RestoreChoice(), NullLogger<AutomaticBackupPruner>.Instance),
            backups,
            NullLogger<BackUpLibraryCommandHandler>.Instance).Handle(command, Token);
}
