using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;

namespace MediaFileClassifier.Ui.Tests.Backups;

/// <summary>
/// The manual backup's run (E02-S09, MFC-193).
/// </summary>
public sealed class LibraryBackupRunnerTests
{
    private readonly BackupBed bed = new();

    private LibraryBackupRunner Runner => bed.Runner;

    [Fact]
    public async Task Start_SendsTheChoices_AndOnlyOneRunsAtATime()
    {
        var first = Runner.StartAsync("Photos", BackupBed.Folder, includeThumbnails: true);
        var second = Runner.StartAsync("Other", @"F:\Other", includeThumbnails: false);

        Assert.Same(first, second);
        var backup = Assert.Single(bed.Sender.Backups);
        Assert.Equal((BackupBed.Folder, true, false), (backup.Command.Folder, backup.Command.IncludeThumbnails, backup.Command.IsAutomatic));
        Assert.Equal((BackupRunState.Running, "Photos"), (Runner.State, Runner.LibraryName));
        backup.Succeed();
        await first;
        Assert.Equal(BackupRunState.Done, Runner.State);
        Assert.Equal(BackupBed.File(), Runner.Backup);
    }

    [Fact]
    public void Start_TakesBackTheToastOfAnEarlierBackup()
    {
        var toasts = new NotificationService(new InMemorySettingsStore(), action => action());
        var dismissed = new List<string>();
        toasts.Dismissed += (_, key) => dismissed.Add(key);
        using var runner = new LibraryBackupRunner(bed.Sender, bed.Notifications, bed.Platform, bed.Localizer, post: action => action(), toasts: toasts);

        _ = runner.StartAsync("Photos", BackupBed.Folder, false);

        Assert.Equal(["backup"], dismissed);
    }

    [Fact]
    public void Progress_IsPassedOnOncePerStageAndPercent()
    {
        _ = Runner.StartAsync("Photos", BackupBed.Folder, false);
        var changes = 0;
        Runner.Changed += (_, _) => changes++;

        bed.Sender.Last.Report(LibraryBackupStage.Packing, 0.100);
        bed.Sender.Last.Report(LibraryBackupStage.Packing, 0.104);
        bed.Sender.Last.Report(LibraryBackupStage.Packing, 0.110);
        bed.Sender.Last.Report(LibraryBackupStage.Checking, null);

        Assert.Equal(3, changes);
        Assert.Equal((LibraryBackupStage.Checking, (double?)null), (Runner.Stage, Runner.Fraction));
    }

    [Fact]
    public void Progress_OfAnEarlierRun_IsIgnored()
    {
        _ = Runner.StartAsync("Photos", BackupBed.Folder, false);
        var earlier = bed.Sender.Last;
        earlier.Succeed();
        _ = Runner.StartAsync("Photos", BackupBed.Folder, false);

        earlier.Report(LibraryBackupStage.Checking, 0.5);

        Assert.Equal((LibraryBackupStage.CopyingDatabase, (double?)null), (Runner.Stage, Runner.Fraction));
    }

    [Fact]
    public async Task Cancel_EndsIdle_WithoutAToast()
    {
        var run = Runner.StartAsync("Photos", BackupBed.Folder, false);

        await Runner.CancelAndWaitAsync();

        Assert.True(run.IsCompletedSuccessfully);
        Assert.Equal(BackupRunState.Idle, Runner.State);
        Assert.Empty(bed.Notifications.Sent);
    }

    [Fact]
    public async Task Success_WithTheWindowClosed_SaysSo_AndTheToastShowsTheFile()
    {
        _ = Runner.StartAsync("Photos", BackupBed.Folder, false);
        bed.Sender.Last.Succeed();

        var toast = Assert.Single(bed.Notifications.Sent);
        Assert.Equal((NotificationSeverity.Success, "Photos was backed up."), (toast.Severity, toast.Message));
        Assert.True(toast.IsKept);
        await new NotificationActionRunner(new CommandRegistry([], TestLocalizer.EnUs(), new FakeCapabilityGate()), bed.Platform).RunAsync(toast.Action!);
        var shown = Assert.Single(bed.Platform.Revealed);
        Assert.Equal((BackupBed.Folder, "Photos.mfcbackup"), (shown.Folder.Id, shown.RelativePath));
    }

    [Fact]
    public void Failure_WithTheWindowClosed_SaysWhy_AndTryAgainRunsTheSameBackup()
    {
        _ = Runner.StartAsync("Photos", BackupBed.Folder, true);
        bed.Sender.Last.Fail(BackUpLibraryFailure.NotWritable);

        var toast = Assert.Single(bed.Notifications.Sent);
        Assert.Equal((NotificationSeverity.Warning, true), (toast.Severity, toast.Sticky));
        Assert.Equal("Couldn't back up the library. The app can't write to the backup folder.", toast.Message);
        _ = toast.Action!.Run!();

        Assert.Equal(2, bed.Sender.Backups.Count);
        Assert.Equal((BackupBed.Folder, true), (bed.Sender.Last.Command.Folder, bed.Sender.Last.Command.IncludeThumbnails));
        Assert.Equal(BackupRunState.Running, Runner.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void End_WithTheWindowOpen_IsAlreadySeen(bool succeeds)
    {
        Runner.IsDialogOpen = true;
        _ = Runner.StartAsync("Photos", BackupBed.Folder, false);

        if (succeeds)
        {
            bed.Sender.Last.Succeed();
        }
        else
        {
            bed.Sender.Last.Fail(BackUpLibraryFailure.Other);
        }

        Assert.True(Assert.Single(bed.Notifications.Sent).IsSeen);
    }

    [Fact]
    public async Task ASenderThatThrows_IsAFailure()
    {
        var run = Runner.StartAsync("Photos", BackupBed.Folder, false);

        bed.Sender.Last.Result.SetException(new InvalidOperationException("boom"));
        await run;

        Assert.Equal((BackupRunState.Failed, BackUpLibraryFailure.Other), (Runner.State, Runner.Failure));
    }

    [Fact]
    public void Acknowledge_ForgetsAnEndedBackup_ButNotARunningOne()
    {
        _ = Runner.StartAsync("Photos", BackupBed.Folder, false);
        Runner.Acknowledge();
        Assert.Equal(BackupRunState.Running, Runner.State);

        bed.Sender.Last.Succeed();
        Runner.Acknowledge();

        Assert.Equal(BackupRunState.Idle, Runner.State);
    }

    [Fact]
    public async Task Retry_WithoutAnEarlierBackup_DoesNothing()
    {
        await Runner.RetryAsync();

        Assert.Empty(bed.Sender.Backups);
        Assert.Equal(BackupRunState.Idle, Runner.State);
    }

    [Fact]
    public async Task Retry_AfterAnotherLibraryWasOpened_DoesNothing()
    {
        _ = Runner.StartAsync("Photos", BackupBed.Folder, false);
        bed.Sender.Last.Fail(BackUpLibraryFailure.Other);
        await bed.OpenAsync("Other");

        // A library is open now, and it is not the one that failed.
        await Runner.RetryAsync();

        Assert.Single(bed.Sender.Backups);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reveal_ThatFailsOrIsUnsupported_IsQuiet(bool supported)
    {
        bed.Platform.CanRevealInFileExplorer = supported;
        bed.Platform.RevealError = new IOException("no");
        _ = Runner.StartAsync("Photos", BackupBed.Folder, false);
        bed.Sender.Last.Succeed();

        await Runner.RevealAsync();

        Assert.Equal(supported ? 1 : 0, bed.Platform.Revealed.Count);
    }

    [Theory]
    [InlineData(BackUpLibraryFailure.FolderNotFound, null, "The backup folder can't be found. Is its drive connected?")]
    [InlineData(BackUpLibraryFailure.NoSpace, null, "The drive E: is full. Free some space or choose another folder.")]
    [InlineData(BackUpLibraryFailure.CheckFailed, null, "The finished backup didn't pass its check. Try again, or check the library in Settings › Library.")]
    [InlineData(BackUpLibraryFailure.AlreadyRunning, null, "Something went wrong. The log has the details.")]
    public void FailureText_NamesTheReason(BackUpLibraryFailure failure, long? missing, string expected) =>
        Assert.Equal(expected, BackupTexts.Failure(bed.Localizer, failure, BackupBed.Folder, missing));

    [Fact]
    public void FailureText_WithTheMissingSpace_AndADriveForAPathWithoutRoot()
    {
        var text = BackupTexts.Failure(bed.Localizer, BackUpLibraryFailure.NoSpace, BackupBed.Folder, 1024);

        Assert.StartsWith("The drive E: is full. Free ", text, StringComparison.Ordinal);
        Assert.Contains(Format.FileSize(1024), text, StringComparison.Ordinal);
        Assert.Equal("relative", BackupTexts.Drive("relative"));
    }
}
