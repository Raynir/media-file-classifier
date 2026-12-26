using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Maintenance;
using MediaFileClassifier.Ui.Tests.Backups;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.GetLibraryBackupFiles;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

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

    [Fact]
    public Task Automatic_IsOffUntilChosen_AndEachChoiceIsSaved() => TestApp.RunAsync(async () =>
    {
        var library = await bed.OpenAsync();
        var id = library.Library.Id;
        var section = Section();
        await section.AttachAsync();

        Assert.Equal(["Off", "Daily", "Weekly", "Monthly"], section.IntervalOptions.Select(option => option.Label));
        Assert.False(section.IsAutomatic);
        Assert.False(section.IsDue);
        Assert.False(section.HasFailed);
        Assert.Equal(AutomaticBackupOptions.DefaultKeepLast, section.KeepLast);

        Choose(section, BackupInterval.Daily);
        section.KeepLast = 12;
        section.IncludeThumbnails = true;

        Assert.True(section.IsAutomatic);
        Assert.Equal(new AutomaticBackupOptions(BackupInterval.Daily, 12, true), bed.Settings.Automatic(id));
        Assert.False(bed.Settings.IncludeThumbnails(id));
        Assert.Empty(bed.Sender.Backups);
    });

    [Fact]
    public Task AnEmptiedNumber_KeepsTheSavedOne() => TestApp.RunAsync(async () =>
    {
        var library = await bed.OpenAsync();
        bed.Settings.SaveAutomatic(library.Library.Id, new AutomaticBackupOptions(BackupInterval.Weekly, 7));
        var section = Section();
        await section.AttachAsync();

        section.KeepLast = null;
        section.IncludeThumbnails = true;

        Assert.Equal(new AutomaticBackupOptions(BackupInterval.Weekly, 7, true), bed.Settings.Automatic(library.Library.Id));
        Assert.Null(section.KeepLast);

        section.RestoreKeepLast();

        Assert.Equal(7, section.KeepLast);
    });

    [Fact]
    public Task AnotherLibrary_ShowsItsOwnChoices_AndKeepsTheFirstOnes() => TestApp.RunAsync(async () =>
    {
        var first = await bed.OpenAsync();
        var chosen = new AutomaticBackupOptions(BackupInterval.Monthly, 9, true);
        bed.Settings.SaveAutomatic(first.Library.Id, chosen);
        var section = Section();
        await section.AttachAsync();

        var second = await bed.OpenAsync("Other");

        Assert.False(section.IsAutomatic);
        Assert.Equal(AutomaticBackupOptions.DefaultKeepLast, section.KeepLast);
        Assert.Equal(chosen, bed.Settings.Automatic(first.Library.Id));
        Assert.Equal(new AutomaticBackupOptions(), bed.Settings.Automatic(second.Library.Id));
    });

    [Fact]
    public Task TheDueLine_ShowsOnlyWhenABackupWillStartSoon() => TestApp.RunAsync(async () =>
    {
        await bed.OpenAsync();
        using var scheduler = Scheduler(bed.Runner);
        scheduler.Start();
        var section = Section(scheduler: scheduler);
        await section.AttachAsync();

        Choose(section, BackupInterval.Weekly);
        Assert.True(section.IsDue);

        _ = bed.Runner.StartAutomaticAsync();
        Assert.False(section.IsDue);

        // Cancelled by the user: the schedule waits a day, so nothing starts soon.
        bed.Runner.Cancel();
        await TestWait.UntilAsync(() => bed.Runner.State == BackupRunState.Idle, () => "idle after the cancel");

        Assert.True(scheduler.IsOverdue);
        Assert.True(scheduler.IsPutOff);
        Assert.False(section.IsDue);

        bed.Clock.Advance(AutomaticBackupTiming.RetryDelay);
        Assert.False(scheduler.IsPutOff);
    });

    [Fact]
    public Task AFailedAutomaticBackup_ShowsWhy_AndTryAgainMakesOne() => TestApp.RunAsync(async () =>
    {
        var library = await bed.OpenAsync();
        bed.Settings.SaveAutomatic(library.Library.Id, new AutomaticBackupOptions(BackupInterval.Daily));
        var section = Section();
        await section.AttachAsync();

        _ = bed.Runner.StartAutomaticAsync();
        bed.Sender.Last.Fail(BackUpLibraryFailure.FolderNotFound);

        var reason = bed.Localizer.Get("Backup_Failed_FolderNotFound");
        Assert.Equal($"The last automatic backup failed on {Format.DateTime(BackupBed.Now)}. {reason}", section.FailedText);
        Assert.True(section.HasFailed);
        Assert.False(section.IsDue);
        Assert.False(section.IsBlocked);
        Assert.True(section.TryAgainCommand.CanExecute(null));

        section.TryAgainCommand.Execute(null);

        Assert.True(bed.Runner.IsAutomatic);
        Assert.Equal(2, bed.Sender.Backups.Count);
        Assert.False(section.TryAgainCommand.CanExecute(null));

        bed.Sender.Last.Succeed();

        Assert.False(section.HasFailed);
    });

    [Fact]
    public Task AFailure_IsHiddenWhileTheScheduleIsOff() => TestApp.RunAsync(async () =>
    {
        var library = await bed.OpenAsync();
        bed.Settings.RecordAutomaticFailure(library.Library.Id, new AutomaticBackupResult(BackupBed.Now, BackupBed.Folder, BackUpLibraryFailure.Other));
        var section = Section();
        await section.AttachAsync();
        Assert.False(section.HasFailed);

        Choose(section, BackupInterval.Weekly);
        Assert.True(section.HasFailed);

        Choose(section, BackupInterval.Off);
        Assert.False(section.HasFailed);
        Assert.False(section.TryAgainCommand.CanExecute(null));
    });

    [Fact]
    public Task WhileOtherWorkBlocksBackups_TryAgainIsDisabledWithTheReason() => TestApp.RunAsync(async () =>
    {
        var library = await bed.OpenAsync();
        bed.Settings.SaveAutomatic(library.Library.Id, new AutomaticBackupOptions(BackupInterval.Daily));
        bed.Settings.RecordAutomaticFailure(library.Library.Id, new AutomaticBackupResult(BackupBed.Now, BackupBed.Folder, BackUpLibraryFailure.Other));
        var maintenance = new MaintenanceRunner();
        using var runner = new LibraryBackupRunner(
            bed.Sender, bed.Notifications, bed.Platform, bed.Localizer, post: action => action(), session: bed.Session, maintenance: maintenance, settings: bed.Settings, clock: bed.Clock);
        var section = Section(runner);
        await section.AttachAsync();
        var release = new TaskCompletionSource();

        var work = maintenance.RunAsync(MaintenanceTask.CheckIntegrity, async (_, _) =>
        {
            await release.Task;
            return 0;
        });

        Assert.True(section.IsBlocked);
        Assert.False(section.TryAgainCommand.CanExecute(null));

        release.SetResult();
        await work;

        await TestWait.UntilAsync(() => section.TryAgainCommand.CanExecute(null), () => "Try again after the maintenance");
        Assert.False(section.IsBlocked);
    });

    [Fact]
    public Task WeeklyTurnedOnInTheBackupWindow_ShowsWhenItCloses() => TestApp.RunAsync(async () =>
    {
        var library = await bed.OpenAsync();
        var section = Section();
        await section.AttachAsync();
        _ = bed.Runner.StartAsync("Photos", BackupBed.Folder, false);
        bed.Sender.Last.Succeed();

        bed.Settings.SaveAutomatic(library.Library.Id, new AutomaticBackupOptions(BackupInterval.Weekly));
        bed.Runner.Acknowledge();

        Assert.True(section.IsAutomatic);
        Assert.Equal(BackupInterval.Weekly, section.SelectedInterval.Value);
    });

    private static void Choose(LibraryBackupsSectionViewModel section, BackupInterval interval) =>
        section.SelectedInterval = section.IntervalOptions.Single(option => (BackupInterval)option.Value == interval);

    private LibraryBackupScheduler Scheduler(LibraryBackupRunner runner) =>
        new(bed.Session, runner, bed.Settings, bed.Sender, bed.Clock, post: action => action());

    private LibraryBackupsSectionViewModel Section(LibraryBackupRunner? runner = null, LibraryBackupScheduler? scheduler = null)
    {
        runner ??= bed.Runner;
        var commands = new BackupCommands(bed.Session, runner, bed.Dialogs, bed.Localizer);
        var registry = new CommandRegistry([commands], bed.Localizer, new FakeCapabilityGate());
        return new LibraryBackupsSectionViewModel(
            bed.Session, registry, runner, scheduler ?? Scheduler(runner), bed.Sender, bed.Settings, bed.Dialogs, bed.Platform, folders, bed.Localizer, action => action());
    }
}
