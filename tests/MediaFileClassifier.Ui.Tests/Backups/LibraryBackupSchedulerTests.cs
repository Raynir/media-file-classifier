using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Maintenance;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

namespace MediaFileClassifier.Ui.Tests.Backups;

/// <summary>
/// Automatic backups while a library is open (MFC-368), on a clock the tests move.
/// </summary>
public sealed class LibraryBackupSchedulerTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    [Fact]
    public Task Off_NothingStarts() => RunAsync(BackupInterval.Off, async bed =>
    {
        bed.Clock.Advance(TimeSpan.FromDays(40));

        Assert.Empty(bed.Backups);
        Assert.False(bed.Scheduler.IsOverdue);
        await Task.CompletedTask;
    });

    [Fact]
    public Task Overdue_StartsFiveMinutesAfterOpening_WithTheSavedChoices_AndIsSilent() => RunAsync(BackupInterval.Weekly, async bed =>
    {
        Assert.True(bed.Scheduler.IsOverdue);
        bed.Clock.Advance(Delay - Minute);
        Assert.Empty(bed.Backups);

        bed.Clock.Advance(Minute);

        var command = Assert.Single(bed.Backups).Command;
        Assert.Equal((bed.Bed.Settings.SuggestedFolder("Photos"), true, true, 3), (command.Folder, command.IncludeThumbnails, command.IsAutomatic, command.KeepLast));
        Assert.Equal((BackupRunState.Running, true), (bed.Runner.State, bed.Runner.IsAutomatic));
        bed.Succeed();
        Assert.Empty(bed.Toasts);
        Assert.False(bed.Scheduler.IsOverdue);
        Assert.Equal(command.Folder, bed.Bed.Settings.ChosenFolder(bed.Id));
        Assert.Null(bed.Bed.Settings.LastAutomatic(bed.Id)!.Failure);

        bed.Clock.Advance(TimeSpan.FromDays(7) - Minute);
        Assert.Single(bed.Backups);
        bed.Clock.Advance(Minute);
        Assert.Equal(2, bed.Backups.Count);
        await Task.CompletedTask;
    });

    [Fact]
    public Task AManualBackup_PutsTheNextAutomaticOneOff() => RunAsync(BackupInterval.Daily, async bed =>
    {
        _ = bed.Runner.StartAsync("Photos", BackupBed.Folder, false);
        bed.Succeed();

        bed.Clock.Advance(TimeSpan.FromHours(23));

        Assert.Single(bed.Backups);
        bed.Clock.Advance(TimeSpan.FromHours(1));
        Assert.True(bed.Bed.Sender.Last.Command.IsAutomatic);
        await Task.CompletedTask;
    });

    [Fact]
    public Task TurnedOnLater_OrChanged_WaitsFiveMinutesFromThen() => RunAsync(BackupInterval.Off, async bed =>
    {
        bed.Clock.Advance(TimeSpan.FromHours(1));
        bed.Choose(BackupInterval.Daily);
        bed.Clock.Advance(Delay);
        Assert.Empty(bed.Backups);
        bed.Bed.Settings.Save(bed.Id, @"F:\Mine", includeThumbnails: false);
        bed.Clock.Advance(Delay);
        Assert.Empty(bed.Backups);

        bed.Clock.Advance(Minute);

        Assert.Equal(@"F:\Mine", Assert.Single(bed.Backups).Command.Folder);
        await Task.CompletedTask;
    });

    [Fact]
    public Task WaitsForALibraryTask_ARestore_AndAnOpenBackupWindow() => RunAsync(BackupInterval.Daily, async bed =>
    {
        var release = new TaskCompletionSource();
        var task = bed.Maintenance.RunAsync(MaintenanceTask.CheckIntegrity, async (_, _) =>
        {
            await release.Task;
            return 0;
        });
        bed.Clock.Advance(Delay * 2);
        Assert.Empty(bed.Backups);
        release.SetResult();
        await task;

        using (bed.Restores.Begin())
        {
            bed.Clock.Advance(Delay);
            Assert.Empty(bed.Backups);
        }

        var restoreWindow = new TaskCompletionSource();
        var shown = new RestoreChoiceDialogs(new HeldDialogs(restoreWindow.Task), bed.Choice).ShowRestoreAsync();
        bed.Clock.Advance(Delay);
        Assert.Empty(bed.Backups);
        restoreWindow.SetResult();
        await shown;

        bed.Runner.IsDialogOpen = true;
        bed.Clock.Advance(Delay);
        Assert.Empty(bed.Backups);
        bed.Runner.IsDialogOpen = false;

        bed.Clock.Advance(Minute);

        Assert.Single(bed.Backups);
    });

    [Fact]
    public Task AManualBackupRunning_IsNotDoubled() => RunAsync(BackupInterval.Daily, async bed =>
    {
        _ = bed.Runner.StartAsync("Photos", BackupBed.Folder, false);

        bed.Clock.Advance(TimeSpan.FromHours(1));

        Assert.False(Assert.Single(bed.Backups).Command.IsAutomatic);
        await Task.CompletedTask;
    });

    [Fact]
    public Task Failed_TellsOnce_TriesAgainAfterADay_AndTellsAgainOnlyForANewReasonOrAfterASuccess() => RunAsync(BackupInterval.Daily, async bed =>
    {
        bed.Clock.Advance(Delay);
        bed.Fail(BackUpLibraryFailure.NotWritable);
        var toast = Assert.Single(bed.Toasts);
        Assert.Equal((NotificationSeverity.Warning, true), (toast.Severity, toast.Sticky));
        Assert.Equal("Couldn't make the automatic backup of Photos. The app can't write to the backup folder.", toast.Message);
        Assert.Equal(BackUpLibraryFailure.NotWritable, bed.Bed.Settings.LastAutomatic(bed.Id)!.Failure);
        Assert.True(bed.Scheduler.IsOverdue);

        bed.Clock.Advance(TimeSpan.FromDays(1) - Minute);
        Assert.Single(bed.Backups);
        bed.Clock.Advance(Minute);
        Assert.Equal(2, bed.Backups.Count);
        bed.Fail(BackUpLibraryFailure.NotWritable);
        Assert.Single(bed.Toasts);

        bed.Clock.Advance(TimeSpan.FromDays(1));
        bed.Fail(BackUpLibraryFailure.CheckFailed);
        Assert.Equal(2, bed.Toasts.Count);

        bed.Clock.Advance(TimeSpan.FromDays(1));
        bed.Succeed();
        bed.Clock.Advance(TimeSpan.FromDays(1));
        bed.Fail(BackUpLibraryFailure.NotWritable);
        Assert.Equal(3, bed.Toasts.Count);
        await Task.CompletedTask;
    });

    [Fact]
    public Task Failed_TryAgain_UsesTheFolderOfNow_AndTellsTheSameReasonAgain() => RunAsync(BackupInterval.Daily, async bed =>
    {
        bed.Clock.Advance(Delay);
        bed.Fail(BackUpLibraryFailure.NotWritable);
        bed.Bed.Settings.Save(bed.Id, @"F:\Mine", includeThumbnails: false);

        _ = bed.Toasts[0].Action!.Run!();

        var command = bed.Bed.Sender.Last.Command;
        Assert.Equal((@"F:\Mine", true, 3), (command.Folder, command.IsAutomatic, command.KeepLast));
        bed.Fail(BackUpLibraryFailure.NotWritable);
        Assert.Equal(2, bed.Toasts.Count);
        await Task.CompletedTask;
    });

    [Fact]
    public Task Failed_TryAgainCancelled_TellsTheSameReasonTheNextTime() => RunAsync(BackupInterval.Daily, async bed =>
    {
        bed.Clock.Advance(Delay);
        bed.Fail(BackUpLibraryFailure.NotWritable);
        _ = bed.Toasts[0].Action!.Run!();
        await bed.Runner.CancelAndWaitAsync();

        bed.Clock.Advance(TimeSpan.FromDays(1));
        bed.Fail(BackUpLibraryFailure.NotWritable);

        Assert.Equal(2, bed.Toasts.Count);
    });

    [Fact]
    public Task TryAgain_OnAManualBackupsToast_RepeatsThatOne_ThoughAnAutomaticOneRanSince() => RunAsync(BackupInterval.Daily, async bed =>
    {
        _ = bed.Runner.StartAsync("Photos", BackupBed.Folder, includeThumbnails: false);
        bed.Fail(BackUpLibraryFailure.Other);
        bed.Clock.Advance(Delay);
        await bed.Runner.CancelAndWaitAsync();

        _ = bed.Toasts[0].Action!.Run!();

        var command = bed.Bed.Sender.Last.Command;
        Assert.Equal((BackupBed.Folder, false, false), (command.Folder, command.IncludeThumbnails, command.IsAutomatic));
    });

    [Fact]
    public Task AnotherLibrary_HasItsOwnToast_AndTryAgainOfTheFirstDoesNothingThere() => RunAsync(BackupInterval.Daily, async bed =>
    {
        bed.Clock.Advance(Delay);
        bed.Fail(BackUpLibraryFailure.NotWritable);
        var other = await bed.Bed.OpenAsync("Archive");
        bed.Bed.Settings.SaveAutomatic(other.Library.Id, new AutomaticBackupOptions(BackupInterval.Daily));
        bed.Clock.Advance(Delay + Minute);
        Assert.Equal(2, bed.Backups.Count);
        bed.Fail(BackUpLibraryFailure.NotWritable);

        Assert.Equal(2, bed.Toasts.Count);
        Assert.NotEqual(bed.Toasts[0].Key, bed.Toasts[1].Key);
        _ = bed.Toasts[0].Action!.Run!();
        Assert.Equal(2, bed.Backups.Count);
    });

    [Fact]
    public Task Failed_OpenedAgain_TriesAfterFiveMinutes_WithoutTellingAgain() => RunAsync(BackupInterval.Monthly, async bed =>
    {
        bed.Clock.Advance(Delay);
        bed.Fail(BackUpLibraryFailure.NoSpace);

        await bed.ReopenAsync();
        bed.Clock.Advance(Delay);

        Assert.Equal(2, bed.Backups.Count);
        bed.Fail(BackUpLibraryFailure.NoSpace);
        Assert.Single(bed.Toasts);
    });

    [Fact]
    public Task CancelledByTheUser_IsNoFailure_AndIsTriedAfterADay() => RunAsync(BackupInterval.Daily, async bed =>
    {
        bed.Clock.Advance(Delay);

        await bed.Runner.CancelAndWaitAsync();

        Assert.Equal(BackupRunState.Idle, bed.Runner.State);
        Assert.Null(bed.Bed.Settings.LastAutomatic(bed.Id));
        bed.Clock.Advance(TimeSpan.FromDays(1) - Minute);
        Assert.Single(bed.Backups);
        bed.Clock.Advance(Minute);
        Assert.Equal(2, bed.Backups.Count);
        Assert.Empty(bed.Toasts);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ARestoreOrSwitch_EndingTheBackupAfterTheNextLibraryOpened_DoesntDelayThatOne(bool cancelled) => RunAsync(BackupInterval.Daily, async bed =>
    {
        bed.Clock.Advance(Delay);
        var old = bed.Bed.Sender.Last;
        await bed.ReopenAsync();
        if (cancelled)
        {
            old.Result.SetCanceled(TestContext.Current.CancellationToken);
        }
        else
        {
            old.Fail(BackUpLibraryFailure.Other);
        }

        Assert.Empty(bed.Toasts);
        Assert.Null(bed.Bed.Settings.LastAutomatic(bed.Id));
        bed.Clock.Advance(Delay - Minute);
        Assert.Single(bed.Backups);
        bed.Clock.Advance(Minute);
        Assert.Equal(2, bed.Backups.Count);
    });

    [Fact]
    public Task DriveMissing_StartsOnceItsBack_WithoutWaitingADay() => RunAsync(BackupInterval.Daily, async bed =>
    {
        bed.DriveConnected = false;
        bed.Clock.Advance(Delay);
        bed.Fail(BackUpLibraryFailure.FolderNotFound);
        Assert.Equal(1, bed.DriveChecks);
        bed.Clock.Advance(TimeSpan.FromMinutes(20));
        Assert.Single(bed.Backups);
        Assert.InRange(bed.DriveChecks, 3, 5);

        bed.DriveConnected = true;
        bed.Clock.Advance(Delay + Minute + Minute);

        Assert.Equal(2, bed.Backups.Count);
        bed.Succeed();
        var checks = bed.DriveChecks;
        bed.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(checks, bed.DriveChecks);
        await Task.CompletedTask;
    });

    [Fact]
    public Task FolderNotFound_ThoughTheDriveIsThere_WaitsADay() => RunAsync(BackupInterval.Daily, async bed =>
    {
        bed.Clock.Advance(Delay);
        bed.Fail(BackUpLibraryFailure.FolderNotFound);

        bed.Clock.Advance(TimeSpan.FromDays(1) - Minute);

        Assert.Single(bed.Backups);
        Assert.Equal(1, bed.DriveChecks);
        await Task.CompletedTask;
    });

    [Fact]
    public Task NoLibraryOpen_NothingRuns_AndNothingStartsWhileQuitting() => RunAsync(BackupInterval.Daily, async bed =>
    {
        await bed.Session.SetCurrentAsync(null);
        bed.Clock.Advance(TimeSpan.FromDays(2));
        Assert.Empty(bed.Backups);
        Assert.False(bed.Scheduler.IsOverdue);
        Assert.Equal(0, bed.Clock.ActiveTimerCount);

        await bed.ReopenAsync();
        await bed.Runner.StopAsync();
        bed.Clock.Advance(TimeSpan.FromDays(2));

        Assert.Empty(bed.Backups);
    });

    [Fact]
    public Task WhenTheEndCantBeSaved_TheBackupIsNotRepeatedAtOnce() => RunAsync(BackupInterval.Daily, async bed =>
    {
        bed.Clock.Advance(Delay);
        bed.Bed.SettingsService.SaveError = new IOException("disk full");
        bed.Succeed();
        Assert.Equal(BackupRunState.Done, bed.Runner.State);

        bed.Clock.Advance(TimeSpan.FromHours(1));

        Assert.Single(bed.Backups);
        await Task.CompletedTask;
    });

    private static Task RunAsync(BackupInterval interval, Func<ScheduleBed, Task> body) => TestApp.RunAsync(async () =>
    {
        using var bed = new ScheduleBed();
        await bed.ReopenAsync();
        bed.Choose(interval);
        bed.Scheduler.Start();
        await body(bed);
    });

    private sealed class HeldDialogs(Task closed) : IBackupDialogs
    {
        public Task ShowBackUpAsync() => closed;

        public Task ShowRestoreAsync() => closed;

        public Task ShowUndoRestoreAsync(string restoreId) => closed;

        public Task ShowRestoreAsNewAsync(string? backupPath) => closed;
    }

    private sealed class ScheduleBed : IDisposable
    {
        public ScheduleBed()
        {
            Library = BackupBed.Library();
            Runner = new LibraryBackupRunner(Bed.Sender, Bed.Notifications, Bed.Platform, Bed.Localizer, post: action => action(), session: Session, maintenance: Maintenance, settings: Bed.Settings, clock: Clock);
            Scheduler = new LibraryBackupScheduler(Session, Runner, Bed.Settings, Bed.Sender, Clock, Restores, Choice, post: action => action());
            Bed.Sender.Answer = request =>
            {
                Assert.IsType<IsBackupDriveConnectedQuery>(request);
                DriveChecks++;
                return DriveConnected;
            };
        }

        public BackupBed Bed { get; } = new();

        public MaintenanceRunner Maintenance { get; } = new();

        public RestoreActivity Restores { get; } = new();

        public RestoreChoice Choice { get; } = new();

        public LibraryBackupRunner Runner { get; }

        public LibraryBackupScheduler Scheduler { get; }

        public BackupSession Session => Bed.Session;

        public Testing.Timing.ManualClock Clock => Bed.Clock;

        public IReadOnlyCollection<HeldBackup> Backups => Bed.Sender.Backups;

        public IReadOnlyList<Notification> Toasts => Bed.Notifications.Sent;

        public Domain.Identity.Id<Domain.Libraries.Library> Id => Library.Library.Id;

        public bool DriveConnected { get; set; } = true;

        public int DriveChecks { get; private set; }

        private IOpenLibrary Library { get; }

        public void Choose(BackupInterval interval) => Bed.Settings.SaveAutomatic(Id, new AutomaticBackupOptions(interval, 3, IncludeThumbnails: true));

        // The same library again, as another open library, the way a restore or a switch and back leaves it.
        public Task ReopenAsync() => Session.SetCurrentAsync(BackupBed.Library(of: Library.Library));

        public void Succeed() => Bed.Sender.Last.Succeed(Clock.GetUtcNow());

        public void Fail(BackUpLibraryFailure failure) => Bed.Sender.Last.Fail(failure);

        public void Dispose()
        {
            Scheduler.Dispose();
            Runner.Dispose();
        }
    }
}
