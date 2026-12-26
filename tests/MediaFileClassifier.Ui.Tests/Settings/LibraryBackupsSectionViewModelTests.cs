using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tests.Backups;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.UseCases.Libraries.GetLibraryBackupFiles;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

namespace MediaFileClassifier.Ui.Tests.Settings;

/// <summary>
/// Settings › Library › Backups.
/// </summary>
public sealed class LibraryBackupsSectionViewModelTests
{
    private readonly BackupBed bed = new();
    private readonly FakeFolderLauncher folders = new();
    private LibraryBackupFileList list = new(false, []);
    private LibraryRestore? restore;

    public LibraryBackupsSectionViewModelTests() => bed.Sender.Answer = request => request switch
    {
        GetLibraryBackupFilesQuery => list,
        GetLibraryRestoreQuery => restore,
        _ => throw new NotSupportedException(request.GetType().Name),
    };

    [Fact]
    public Task WithNoBackupOrRestore_SaysSo() => TestApp.RunAsync(async () =>
    {
        await bed.OpenAsync();
        var section = Section();

        await section.AttachAsync();

        Assert.Equal("No backup yet", section.LastBackupText);
        Assert.Equal(bed.Settings.SuggestedFolder("Photos"), section.Folder);
        Assert.False(section.FolderExists);
        Assert.False(section.ShowFolderCommand.CanExecute(null));
        Assert.False(section.CanUndo);
        Assert.Empty(section.RestoredText);
    });

    [Fact]
    public Task ShowsTheLastBackupAndRestore_AndUndoRefreshes() => TestApp.RunAsync(async () =>
    {
        await bed.OpenAsync();
        var info = new LibraryBackupInfo(1, default, "Photos", BackupBed.Now, "1", 1, 1, 1, false, false);
        list = new(true, [new LibraryBackupFile("a", 2048, info)]);
        restore = new LibraryRestore("kept-1", BackupBed.Now, BackupBed.Now, BackupBed.Now.AddDays(1));
        var section = Section();

        await section.AttachAsync();

        Assert.Equal($"Last backup: {Format.DateTime(BackupBed.Now)}, {Format.FileSize(2048)}", section.LastBackupText);
        Assert.Equal("Restored to " + Format.DateTime(BackupBed.Now), section.RestoredText);
        Assert.True(section.CanUndo);
        await section.ShowFolderCommand.ExecuteAsync(null);
        Assert.Equal([section.Folder], folders.Opened);

        restore = null;
        await section.UndoRestoreCommand.ExecuteAsync(null);

        Assert.Equal(["undo kept-1"], bed.Dialogs.Shown);
        Assert.False(section.CanUndo);
    });

    [Fact]
    public Task ChangeFolder_SavesIt_AndSaysEarlierBackupsStay() => TestApp.RunAsync(async () =>
    {
        var library = await bed.OpenAsync();
        var section = Section();
        await section.AttachAsync();
        await section.ChangeFolderCommand.ExecuteAsync(null);
        Assert.False(section.FolderChanged);

        bed.Platform.Picked = new FolderHandle(@"F:\New", "New");
        await section.ChangeFolderCommand.ExecuteAsync(null);

        Assert.True(section.FolderChanged);
        Assert.Equal(@"F:\New", section.Folder);
        Assert.Equal(@"F:\New", bed.Settings.ChosenFolder(library.Library.Id));
        await bed.OpenAsync("Other");
        Assert.False(section.FolderChanged);
    });

    [Fact]
    public Task AFinishedBackup_RefreshesTheShownSection() => TestApp.RunAsync(async () =>
    {
        await bed.OpenAsync();
        var section = Section();
        await section.AttachAsync();
        var info = new LibraryBackupInfo(1, default, "Photos", BackupBed.Now, "1", 1, 1, 1, false, false);
        list = new(true, [new LibraryBackupFile("a", 10, info)]);

        _ = bed.Runner.StartAsync("Photos", BackupBed.Folder, false);
        bed.Sender.Last.Succeed();

        Assert.StartsWith("Last backup:", section.LastBackupText, StringComparison.Ordinal);
    });

    private LibraryBackupsSectionViewModel Section()
    {
        var commands = new BackupCommands(bed.Session, bed.Runner, bed.Dialogs, bed.Localizer);
        var registry = new CommandRegistry([commands], bed.Localizer, new FakeCapabilityGate());
        return new LibraryBackupsSectionViewModel(
            bed.Session, registry, bed.Runner, bed.Sender, bed.Settings, bed.Dialogs, bed.Platform, folders, bed.Localizer, action => action());
    }
}
