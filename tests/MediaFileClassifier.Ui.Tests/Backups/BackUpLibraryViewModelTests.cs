using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tests.Export;
using MediaFileClassifier.Ui.ViewModels.Backups;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.DeleteLibrary;
using MediaFileClassifier.UseCases.Libraries.GetLibraryBackupEstimate;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

namespace MediaFileClassifier.Ui.Tests.Backups;

/// <summary>
/// The Back up window (E02-S09).
/// </summary>
public sealed class BackUpLibraryViewModelTests
{
    private readonly BackupBed bed = new();
    private readonly FakeDriveSpace drives = new() { Free = 1_000_000 };
    private LibraryBackupEstimate estimate = new(1000, 100, 500);
    private bool closed;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public BackUpLibraryViewModelTests() => bed.Sender.Answer = request => request switch
    {
        GetLibraryDeletionInfoQuery => new LibraryDeletionInfo(@"D:\Libraries\Photos", "Photos", 1, true, null),
        GetLibraryBackupEstimateQuery => estimate,
        _ => throw new NotSupportedException(request.GetType().Name),
    };

    [Fact]
    public async Task Initialize_ShowsTheChoicesAndSizes()
    {
        var window = await OpenAsync();

        Assert.True(window.IsOptions);
        Assert.Equal("Photos · 1 item", window.Heading);
        Assert.Equal(bed.Settings.SuggestedFolder("Photos"), window.Folder);
        Assert.False(window.IncludeThumbnails);
        Assert.Equal("+ " + Format.FileSize(500), window.ThumbnailsExtra);
        Assert.Equal($"About {Format.FileSize(1100)} · needs {Format.FileSize(2100)} free on D:", window.SizeText);
        Assert.False(window.IsSpaceShort);
        Assert.False(window.IsSameDrive);
        Assert.True(bed.Runner.IsDialogOpen);
    }

    [Fact]
    public async Task Initialize_WithoutTheSizes_StillAllowsTheBackup()
    {
        bed.Sender.Answer = _ => throw new IOException("unreadable");

        var window = await OpenAsync();

        Assert.Equal("Photos", window.Heading);
        Assert.Empty(window.SizeText);
        Assert.Empty(window.ThumbnailsExtra);
        Assert.True(window.BackUpCommand.CanExecute(null));
    }

    [Fact]
    public async Task Initialize_WithoutALibrary_ShowsNothing()
    {
        var window = Create();

        await window.InitializeAsync(Token);

        Assert.Empty(window.Folder);
    }

    [Fact]
    public async Task TooLittleSpace_StopsTheBackup_AndTheThumbnailsCount()
    {
        drives.Free = 2100;
        var window = await OpenAsync();
        Assert.False(window.IsSpaceShort);

        window.IncludeThumbnails = true;

        Assert.True(window.IsSpaceShort);
        Assert.False(window.BackUpCommand.CanExecute(null));
        Assert.Equal($"Needs {Format.FileSize(2600)}, but D: has {Format.FileSize(2100)} free. Choose another folder.", window.NoSpaceText);
        window.IncludeThumbnails = false;
        Assert.True(window.BackUpCommand.CanExecute(null));
        Assert.Empty(window.NoSpaceText);
    }

    [Fact]
    public async Task ChangeFolder_KeepsTheChoice_AndWarnsAboutTheLibrarysDrive()
    {
        var window = await OpenAsync();
        window.IncludeThumbnails = true;
        await window.ChangeFolderCommand.ExecuteAsync(null);
        Assert.Equal(bed.Settings.SuggestedFolder("Photos"), window.Folder);

        bed.Platform.Picked = new FolderHandle(@"D:\Copies", "Copies");
        await window.ChangeFolderCommand.ExecuteAsync(null);

        Assert.Equal(@"D:\Copies", window.Folder);
        Assert.True(window.IsSameDrive);
        var id = bed.Session.Current!.Library.Id;
        Assert.Equal((@"D:\Copies", true), (bed.Settings.ChosenFolder(id), bed.Settings.IncludeThumbnails(id)));
    }

    [Fact]
    public async Task BackUp_SavesTheChoices_AndShowsTheStepsThenTheResult()
    {
        var window = await OpenAsync();
        window.IncludeThumbnails = true;

        window.BackUpCommand.Execute(null);
        bed.Sender.Last.Report(LibraryBackupStage.Packing, 0.5);

        Assert.True(window.IsRunning);
        Assert.Equal("Backing up Photos", window.RunningTitle);
        Assert.Equal([BackupStepState.Done, BackupStepState.Current, BackupStepState.Pending], window.Steps.Select(step => step.State));
        Assert.Equal((50d, "50%", false), (window.Percent, window.PercentText, window.IsIndeterminate));
        Assert.Equal("Backup started.", window.Announcement);
        Assert.True(bed.Settings.IncludeThumbnails(bed.Session.Current!.Library.Id));
        bed.Sender.Last.Report(LibraryBackupStage.Checking, 0.5);
        Assert.True(window.IsIndeterminate);
        Assert.Empty(window.PercentText);

        bed.Sender.Last.Succeed();
        Assert.True(window.IsDone);
        Assert.Equal("Photos.mfcbackup", window.FileName);
        Assert.Equal("Backup made · " + Format.FileSize(2048), window.DoneTitle);
        Assert.All(window.Steps, step => Assert.True(step.IsDone));
        await window.ShowInFolderCommand.ExecuteAsync(null);
        Assert.Single(bed.Platform.Revealed);
    }

    [Fact]
    public async Task Failure_SaysWhy_AndTryAgainRunsAgain()
    {
        var window = await OpenAsync();
        window.BackUpCommand.Execute(null);

        bed.Sender.Last.Fail(BackUpLibraryFailure.NotWritable);

        Assert.True(window.IsFailed);
        Assert.Equal("The app can't write to the backup folder.", window.FailureText);
        Assert.Equal("Backup failed. " + window.FailureText, window.Announcement);
        window.TryAgainCommand.Execute(null);
        Assert.True(window.IsRunning);
        Assert.Equal(2, bed.Sender.Backups.Count);
    }

    [Fact]
    public async Task Failure_ChangingTheFolder_ReturnsToTheChoices()
    {
        var window = await OpenAsync();
        window.BackUpCommand.Execute(null);
        bed.Sender.Last.Fail(BackUpLibraryFailure.FolderNotFound);
        bed.Platform.Picked = new FolderHandle(@"F:\New", "New");

        await window.ChangeFolderCommand.ExecuteAsync(null);

        Assert.True(window.IsOptions);
        Assert.Equal(@"F:\New", window.Folder);
    }

    [Fact]
    public async Task CancelBackup_ReturnsToTheChoices()
    {
        var window = await OpenAsync();
        window.BackUpCommand.Execute(null);
        var run = bed.Runner.StartAsync("Photos", BackupBed.Folder, false);

        window.CancelBackupCommand.Execute(null);
        await run;

        Assert.True(window.IsOptions);
    }

    [Fact]
    public async Task BackUp_AfterTheLibraryWasSwitched_OnlyCloses()
    {
        var window = await OpenAsync();
        await bed.OpenAsync("Other");

        window.BackUpCommand.Execute(null);

        Assert.True(closed);
        Assert.Empty(bed.Sender.Backups);
    }

    [Fact]
    public async Task ClosingTheWindow_LeavesTheBackupRunning_AndAReopenedWindowFollowsIt()
    {
        var window = await OpenAsync();
        window.BackUpCommand.Execute(null);
        window.CloseCommand.Execute(null);
        window.WindowClosed();
        var changes = new List<string?>();
        window.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        Assert.True(closed);
        Assert.False(bed.Runner.IsDialogOpen);
        Assert.Equal(BackupRunState.Running, bed.Runner.State);
        var reopened = await OpenAsync(open: false);
        Assert.True(reopened.IsRunning);
        bed.Sender.Last.Succeed();
        Assert.Empty(changes);
        Assert.True(reopened.IsDone);
    }

    [Fact]
    public async Task Initialize_AfterABackupEndedUnseen_StartsAtTheChoices()
    {
        await bed.OpenAsync();
        _ = bed.Runner.StartAsync("Photos", BackupBed.Folder, false);
        bed.Sender.Last.Succeed();

        var window = await OpenAsync(open: false);

        Assert.True(window.IsOptions);
    }

    private BackUpLibraryViewModel Create()
    {
        var window = new BackUpLibraryViewModel(bed.Sender, bed.Session, bed.Runner, bed.Settings, bed.Platform, drives, bed.Localizer);
        window.CloseRequested += (_, _) => closed = true;
        return window;
    }

    [Fact]
    public async Task AfterAManualBackup_WeeklyIsOfferedOnce_AndOnlyAClickTurnsItOn()
    {
        var window = await OpenAsync();
        var id = bed.Session.Current!.Library.Id;
        window.BackUpCommand.Execute(null);
        Assert.False(window.IsWeeklyOffered);

        bed.Sender.Last.Succeed();

        Assert.True(window.IsWeeklyOffered);
        Assert.Equal(BackupInterval.Off, bed.Settings.Automatic(id).Interval);

        window.TurnOnWeeklyCommand.Execute(null);

        Assert.False(window.IsWeeklyOffered);
        Assert.True(window.IsWeeklyOn);
        Assert.Equal(new AutomaticBackupOptions(BackupInterval.Weekly), bed.Settings.Automatic(id));
    }

    [Fact]
    public async Task TheWeeklyOffer_LeftUnpressed_IsNotMadeAgain()
    {
        var window = await OpenAsync();
        window.BackUpCommand.Execute(null);
        bed.Sender.Last.Succeed();
        window.WindowClosed();

        var again = await OpenAsync(open: false);
        again.BackUpCommand.Execute(null);
        bed.Sender.Last.Succeed();

        Assert.True(again.IsDone);
        Assert.False(again.IsWeeklyOffered);
        Assert.Equal(BackupInterval.Off, bed.Settings.Automatic(bed.Session.Current!.Library.Id).Interval);
    }

    [Fact]
    public async Task ABackupEndedWithTheWindowClosed_LeavesTheOfferForTheNextOne()
    {
        var window = await OpenAsync();
        window.BackUpCommand.Execute(null);
        window.WindowClosed();
        bed.Sender.Last.Succeed();

        var again = await OpenAsync(open: false);
        again.BackUpCommand.Execute(null);
        bed.Sender.Last.Succeed();

        Assert.True(again.IsWeeklyOffered);
    }

    [Fact]
    public async Task TheWeeklyOffer_IsNotMadeWithAutomaticBackupsOn()
    {
        var window = await OpenAsync();
        var id = bed.Session.Current!.Library.Id;
        bed.Settings.SaveAutomatic(id, new AutomaticBackupOptions(BackupInterval.Monthly));
        window.BackUpCommand.Execute(null);

        bed.Sender.Last.Succeed();

        Assert.False(window.IsWeeklyOffered);
        Assert.False(bed.Settings.WeeklyOffered(id));
    }

    [Fact]
    public async Task TheWeeklyOffer_IsNotMadeAfterAnAutomaticOrFailedBackup()
    {
        await bed.OpenAsync();
        var id = bed.Session.Current!.Library.Id;
        _ = bed.Runner.StartAutomaticAsync();
        var window = await OpenAsync(open: false);
        bed.Sender.Last.Succeed();
        Assert.True(window.IsDone);
        Assert.False(window.IsWeeklyOffered);
        window.WindowClosed();

        var again = await OpenAsync(open: false);
        again.BackUpCommand.Execute(null);
        bed.Sender.Last.Fail(BackUpLibraryFailure.Other);

        Assert.False(again.IsWeeklyOffered);
        Assert.False(bed.Settings.WeeklyOffered(id));
    }

    private async Task<BackUpLibraryViewModel> OpenAsync(bool open = true)
    {
        if (open)
        {
            await bed.OpenAsync();
        }

        var window = Create();
        await window.InitializeAsync(Token);
        return window;
    }
}
