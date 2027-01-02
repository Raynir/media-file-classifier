using Avalonia.Threading;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Abstractions.Updates;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.Updates;
using MediaFileClassifier.Ui.Maintenance;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shell.Tray;
using MediaFileClassifier.Ui.Tests.Backups;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Processing;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.UseCases.Analysis.Pipeline;
using MediaFileClassifier.UseCases.Import;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Models.DownloadModel;
using MediaFileClassifier.UseCases.Monitoring;
using MediaFileClassifier.UseCases.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// Tests for what happens when the work ends while the window is hidden: the quit and the notifications (E05-S07-T03).
/// </summary>
public sealed class HiddenWorkTests
{
    private readonly FakeBrowserSession session = new();

    [Fact]
    public Task WorkDone_QuitsAfterThirtySecondsWithoutWork() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5);
        Advance(bed, 60);
        Assert.False(bed.IsClosed);

        bed.Jobs.Pending = 0;
        Advance(bed, 29);
        Assert.False(bed.IsClosed);

        // The queue is counted every five seconds while work is left.
        Advance(bed, 6);
        Assert.True(bed.IsClosed);
        Assert.True(bed.Jobs.Stopped);
    });

    [Fact]
    public Task NewWorkWithinThirtySeconds_StartsTheTimeAgain() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5);
        bed.Jobs.Pending = 0;
        Advance(bed, 20);

        bed.Jobs.Pending = 3;
        Advance(bed, 5);
        bed.Jobs.Pending = 0;
        Advance(bed, 25);
        Assert.False(bed.IsClosed);
        Assert.Empty(Done(bed));

        Advance(bed, 15);
        Assert.True(bed.IsClosed);
        Assert.Single(Done(bed));
    });

    [Fact]
    public Task AJobTooShortToBeCounted_StartsTheTimeAgain() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 0);
        Advance(bed, 20);

        Finish(bed, ImportStages.ImportJob, done: 2);
        Advance(bed, 25);
        Assert.False(bed.IsClosed);

        Advance(bed, 10);
        Assert.True(bed.IsClosed);
    });

    [Theory]
    [InlineData(CloseWindowBehavior.Ask, true, true)]
    [InlineData(CloseWindowBehavior.KeepRunningWhileWorkRemains, true, true)]
    [InlineData(CloseWindowBehavior.AlwaysKeepRunning, true, false)]
    [InlineData(CloseWindowBehavior.Quit, true, false)]
    [InlineData(CloseWindowBehavior.Ask, false, false)]
    public Task OnlyTheSettingsThatHideForWork_Quit(CloseWindowBehavior closing, bool quitWhenDone, bool quits) => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5, quitWhenDone, closing);
        bed.Jobs.Pending = 0;
        Advance(bed, 60);

        Assert.Equal(quits, bed.IsClosed);
        Assert.Single(Done(bed));
    });

    [Fact]
    public Task WindowOpenedMeanwhile_StaysOpen() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5);
        bed.Jobs.Pending = 0;
        Advance(bed, 20);

        bed.Icon.Open();
        Advance(bed, 60);

        Assert.False(bed.IsClosed);
        Assert.Empty(Done(bed));
    });

    [Fact]
    public Task PausedProcessing_NeitherQuitsNorSaysDone() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5);
        bed.Jobs.Pause();
        bed.Jobs.Pending = 0;
        Advance(bed, 120);
        Assert.False(bed.IsClosed);
        Assert.Empty(Done(bed));

        bed.Jobs.Resume();
        Advance(bed, 35);
        Assert.True(bed.IsClosed);
    });

    [Fact]
    public Task ModelDownload_HoldsTheQuitBack_AndShowsOnTheIcon() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 0);
        var download = bed.Downloads.Begin();
        Advance(bed, 120);
        Assert.False(bed.IsClosed);
        Assert.Equal((TrayBadge.Working, "Downloading"), (bed.Icon.Shown!.Badge, bed.Icon.Shown.Status));

        download.Dispose();
        Advance(bed, 40);
        Assert.True(bed.IsClosed);
    });

    [Fact]
    public Task Maintenance_HoldsTheQuitBack_AndShowsOnTheIcon() => TestApp.RunAsync(async () =>
    {
        using var bed = Hide(pending: 0);
        var end = new TaskCompletionSource<int>();
        var run = bed.Maintenance.RunAsync(MaintenanceTask.CompactDatabase, (_, _) => end.Task);
        Advance(bed, 120);
        Assert.False(bed.IsClosed);
        Assert.Equal(TrayBadge.Working, bed.Icon.Shown!.Badge);

        end.SetResult(1);
        await run;
        Advance(bed, 40);
        Assert.True(bed.IsClosed);
    });

    [Fact]
    public Task UpdateDownload_CountsAsWork() => TestApp.RunAsync(async () =>
    {
        var updater = new FakeAppUpdater { Next = new AvailableUpdate("1.7.0", null, 1, null, new Uri("https://example.test/r")) };
        using var updates = new UpdateService(updater, new InMemorySettingsStore(), new ManualClock());
        var remaining = new RemainingWork(updates: updates);
        updater.HoldDownloads();
        await updates.CheckNowAsync(TestContext.Current.CancellationToken);
        Assert.False(await remaining.IsAnyLeftAsync());

        updates.StartDownload();
        Assert.True(await remaining.IsAnyLeftAsync());
        Assert.Equal("Downloading", remaining.DescribeOther(TestLocalizer.EnUs()));

        updater.ReleaseDownload();
        await TestWait.UntilAsync(() => updates.State != UpdateState.Downloading, () => updates.State.ToString());
        Assert.False(await remaining.IsAnyLeftAsync());

        // "Restart when jobs finish" brings the app back with the update; the quit must not come first.
        updates.SetWaitingForJobs(true);
        Assert.True(await remaining.IsAnyLeftAsync());
        Assert.Null(remaining.DescribeOther(TestLocalizer.EnUs()));
    });

    [Fact]
    public Task WorkThatBeginsWhileTheQueueIsCounted_Counts() => TestApp.RunAsync(async () =>
    {
        var jobs = new PausedJobSystem();
        var downloads = new ModelDownloadActivity();
        jobs.Counting = () => downloads.Begin();

        Assert.True(await new RemainingWork(jobs, downloads: downloads).IsAnyLeftAsync());
    });

    [Fact]
    public Task HeldWork_CountsUntilTheLastOneEnds() => TestApp.RunAsync(async () =>
    {
        var work = new LibraryWorkRegistry();
        var remaining = new RemainingWork(work: work);
        var all = work.Hold();
        var one = work.Hold();
        one.Dispose();
        one.Dispose();
        Assert.True(await remaining.IsAnyLeftAsync());
        Assert.Empty(work.GetRunning(session.Current!));

        all.Dispose();
        Assert.False(await remaining.IsAnyLeftAsync());
    });

    [Theory]
    [InlineData(LibraryWorkKind.BulkAction)]
    [InlineData(LibraryWorkKind.ImportMerge)]
    [InlineData(LibraryWorkKind.Undo)]
    public Task LibraryWork_HoldsTheQuitBack(LibraryWorkKind kind) => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 0);
        var work = bed.Work.Begin(session.Current!, kind);
        Advance(bed, 120);
        Assert.False(bed.IsClosed);
        Assert.Equal(TrayBadge.Working, bed.Icon.Shown!.Badge);

        work.Dispose();
        Advance(bed, 40);
        Assert.True(bed.IsClosed);
    });

    [Fact]
    public Task TheAppsOwnCleanUp_DoesNotHoldTheQuitBack() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 0);
        using var work = bed.Work.Begin(session.Current!, LibraryWorkKind.CleanUp);
        Advance(bed, 35);

        Assert.True(bed.IsClosed);
    });

    [Fact]
    public Task Backup_HoldsTheQuitBack() => TestApp.RunAsync(() =>
    {
        var backup = new BackupBed();
        using var bed = Hide(pending: 0, backup: backup);
        _ = backup.Runner.StartAsync("Photos", BackupBed.Folder, false);
        Advance(bed, 120);

        Assert.False(bed.IsClosed);
    });

    [Fact]
    public Task WorkThatCannotBeCounted_KeepsTheAppRunning() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5);
        bed.Jobs.CountError = new IOException("The drive is gone");
        Advance(bed, 120);
        Assert.False(bed.IsClosed);

        bed.Jobs.CountError = null;
        bed.Jobs.Pending = 0;
        Advance(bed, 40);
        Assert.True(bed.IsClosed);
    });

    [Fact]
    public Task Menu_TurnsItOn_AndGivesTheWholeTimeAgain() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5, quitWhenDone: false);
        Assert.Equal(("Quit when the work is done", false), (bed.Icon.Shown!.QuitWhenDoneLabel, bed.Icon.Shown.QuitsWhenDone));
        bed.Jobs.Pending = 0;
        Advance(bed, 300);

        bed.Icon.ToggleQuitWhenDone();
        Assert.True(bed.Icon.Shown.QuitsWhenDone);
        Assert.True(bed.Settings.Get(KnownSettings.QuitWhenDone));
        Advance(bed, 29);
        Assert.False(bed.IsClosed);
        Advance(bed, 3);

        Assert.True(bed.IsClosed);
        Assert.Single(Done(bed));
    });

    [Fact]
    public Task Menu_TurnsItOffAgain() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5);
        Assert.True(bed.Icon.Shown!.QuitsWhenDone);
        bed.Icon.ToggleQuitWhenDone();
        Assert.False(bed.Icon.Shown.QuitsWhenDone);
        bed.Jobs.Pending = 0;
        Advance(bed, 120);

        Assert.False(bed.IsClosed);
    });

    [Fact]
    public Task Menu_DoesNotHaveIt_WithAlwaysKeepRunning() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5, closing: CloseWindowBehavior.AlwaysKeepRunning);

        Assert.Null(bed.Icon.Shown!.QuitWhenDoneLabel);
    });

    [Fact]
    public Task Done_AddsUpTheResults_AndPointsAtTheFailures() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5, quitWhenDone: false);
        Finish(bed, ImportStages.ImportJob, done: 1204);
        Finish(bed, AnalysisStages.AnalysisJob, done: 1192, failed: 12);
        var failures = bed.History.Entries.Single(entry => entry.Message.Contains("12", StringComparison.Ordinal)).Id;
        Finish(bed, ImportStages.ImportJob, done: 1);
        bed.Jobs.Pending = 0;
        Advance(bed, 40);

        var shown = Assert.Single(Done(bed));
        Assert.Equal("All work is done", shown.Title);
        Assert.Equal($"{1205:N0} imported, {1192:N0} analyzed, 12 failed", shown.Details);
        Assert.Equal((session.Current!.Layout.RootDirectory, "browser-tests"), (shown.LibraryDirectory, shown.LibraryName));
        Assert.Equal(["View failed items"], shown.Buttons);
        Assert.Equal(failures, shown.EntryId);
        Assert.False(shown.IsSilent);
    });

    [Fact]
    public Task Done_WithoutFailures_ShowsTheImport() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5, quitWhenDone: false);
        Finish(bed, ImportStages.ImportJob, done: 3);
        var import = Assert.Single(bed.History.Entries).Id;
        bed.Clock.Advance(TimeSpan.FromSeconds(1));
        Finish(bed, AnalysisStages.AnalysisJob, done: 3);
        bed.Jobs.Pending = 0;
        Advance(bed, 40);

        var shown = Assert.Single(Done(bed));
        Assert.Equal("3 imported, 3 analyzed", shown.Details);
        Assert.Equal(["Show imported items"], shown.Buttons);
        Assert.Equal(import, shown.EntryId);
    });

    [Fact]
    public Task Done_WithoutResults_HasOnlyItsTitle() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5, quitWhenDone: false);
        bed.Jobs.Pending = 0;
        Advance(bed, 40);

        var shown = Assert.Single(Done(bed));
        Assert.Null(shown.Details);
        Assert.Null(shown.EntryId);
        Assert.Empty(shown.Buttons);
    });

    [Fact]
    public Task Done_CountsOnlyTheNewFilesOfAWatchedFolder() => TestApp.RunAsync(() =>
    {
        var tally = new MonitoringTally();
        using var bed = Hide(pending: 5, quitWhenDone: false, tally: tally);
        var job = TrayBed.Job(ImportStages.ImportJob, TrayBed.Stage(done: 30, total: 30));
        tally.Add(job.JobId, new MonitoringCounts(Added: 20, Modified: 10, Moved: 0, Missing: 0, @"C:\Photos"));
        Finish(bed, job);
        bed.Jobs.Pending = 0;
        Advance(bed, 40);

        Assert.Equal("20 imported", Assert.Single(Done(bed)).Details);
    });

    [Fact]
    public Task Done_IsSaidAgainOnlyForNewResults_WithTheNewTotals() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5, quitWhenDone: false);
        Finish(bed, ImportStages.ImportJob, done: 3);
        bed.Jobs.Pending = 0;
        Advance(bed, 40);
        bed.System.Shown.Clear();

        // Such as thumbnails: work without a result.
        bed.Jobs.Pending = 2;
        Advance(bed, 10);
        bed.Jobs.Pending = 0;
        Advance(bed, 60);
        Assert.Empty(Done(bed));

        Finish(bed, ImportStages.ImportJob, done: 4);
        Advance(bed, 40);
        Assert.Equal("7 imported", Assert.Single(Done(bed)).Details);
    });

    [Fact]
    public Task HiddenWithNothingToDo_SaysNothing() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 0, closing: CloseWindowBehavior.AlwaysKeepRunning);
        Advance(bed, 60);

        Assert.Empty(Done(bed));
    });

    [Fact]
    public Task HiddenAgain_StartsTheTotalsAgain() => TestApp.RunAsync(() =>
    {
        using var bed = Hide(pending: 5, quitWhenDone: false);
        Finish(bed, ImportStages.ImportJob, done: 3);
        bed.Icon.Open();
        Assert.Equal(HideResult.Hidden, bed.Tray.TryHide());
        Finish(bed, AnalysisStages.AnalysisJob, done: 2);
        bed.Jobs.Pending = 0;
        Advance(bed, 40);

        var shown = Assert.Single(Done(bed));
        Assert.Equal("2 analyzed", shown.Details);
        Assert.Empty(shown.Buttons);
    });

    [Theory]
    [InlineData(false, true, 1)]
    [InlineData(true, false, 0)]
    public Task Done_FollowsTheWindowsSetting_NotTheInformationalOne(bool informational, bool windows, int expected) => TestApp.RunAsync(() =>
    {
        using var bed = Create();
        bed.Settings.SetValue(KnownSettings.InformationalNotifications, informational);
        bed.Settings.SetValue(KnownSettings.WindowsNotifications, windows);
        bed.Jobs.Pending = 5;
        bed.Tray.TryHide();
        bed.Jobs.Pending = 0;
        Advance(bed, 40);

        Assert.Equal(expected, Done(bed).Count);
    });

    [Fact]
    public Task Done_IsTakenBackWhenTheAppComesToTheFront_AlsoAfterAnEarlierClearing() => TestApp.RunAsync(() =>
    {
        using var bed = Create();
        bed.Presence.Set(AppPresenceState.InFront);
        bed.Presence.Set(AppPresenceState.Hidden);
        bed.Jobs.Pending = 5;
        bed.Tray.TryHide();
        bed.Jobs.Pending = 0;
        Advance(bed, 40);
        Assert.Single(Done(bed));

        bed.Presence.Set(AppPresenceState.InFront);

        Assert.Empty(bed.System.Shown);
    });

    [Fact]
    public Task FirstTimeHidden_IsToldOnceEver() => TestApp.RunAsync(() =>
    {
        using var bed = Create();
        bed.Tray.TryHide();

        var notice = Assert.Single(bed.System.Shown);
        Assert.Equal(
            ("Media File Classifier is still working", "Open it from the notification area of the taskbar."),
            (notice.Title, notice.Details));
        Assert.Null(notice.LibraryDirectory);
        Assert.True(bed.App.Current.HiddenNoticeShown);

        bed.Icon.Open();
        bed.System.Shown.Clear();
        bed.Tray.TryHide();
        Assert.Empty(bed.System.Shown);
    });

    [Fact]
    public Task FirstTimeHidden_WaitsUntilWindowsCanShowIt() => TestApp.RunAsync(() =>
    {
        using var bed = Create();
        bed.System.Availability = SystemNotificationAvailability.NotInstalled;
        bed.Tray.TryHide();
        Assert.False(bed.App.Current.HiddenNoticeShown);
        bed.Icon.Open();

        bed.System.Availability = SystemNotificationAvailability.Available;
        bed.Tray.TryHide();

        Assert.Single(bed.System.Shown);
        Assert.True(bed.App.Current.HiddenNoticeShown);
    });

    [Fact]
    public Task FirstTimeHidden_WhenItCannotBeRemembered_StillHides() => TestApp.RunAsync(() =>
    {
        using var bed = Create();
        bed.App.SaveError = new IOException("The file is locked");

        Assert.Equal(HideResult.Hidden, bed.Tray.TryHide());
        Assert.Single(bed.System.Shown);
    });

    [Fact]
    public async Task Settings_TurnItOff_WhereItHasNoEffect()
    {
        await using var app = TestServices.Build();
        await TestApp.RunAsync(() =>
        {
            var settings = app.Services.GetRequiredService<ISettingsStore>();
            var row = app.Services.GetRequiredService<SettingsViewModel>().Categories
                .SelectMany(category => category.Entries)
                .OfType<BooleanSettingItemViewModel>()
                .Single(item => item.Definition == KnownSettings.QuitWhenDone);
            Assert.False(row.Value);
            Assert.True(row.IsEditable);

            settings.SetValue(KnownSettings.CloseWindow, CloseWindowBehavior.AlwaysKeepRunning);
            Assert.False(row.IsEditable);
            settings.SetValue(KnownSettings.CloseWindow, CloseWindowBehavior.Quit);
            Assert.False(row.IsEditable);
            settings.SetValue(KnownSettings.CloseWindow, CloseWindowBehavior.KeepRunningWhileWorkRemains);
            Assert.True(row.IsEditable);
        });
    }

    private static void Advance(TrayBed bed, int seconds)
    {
        for (var second = 0; second < seconds; second++)
        {
            bed.Clock.Advance(TimeSpan.FromSeconds(1));
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static List<SystemNotification> Done(TrayBed bed) => [.. bed.System.Shown.Where(one => one.Key == HiddenWork.DoneKey)];

    private TrayBed Create(BackupBed? backup = null, MonitoringTally? tally = null)
    {
        var bed = new TrayBed(backup?.Runner, session: session, tally: tally);
        bed.Results.Start();
        bed.Presence.Set(AppPresenceState.Hidden);
        return bed;
    }

    private TrayBed Hide(
        int pending,
        bool quitWhenDone = true,
        CloseWindowBehavior closing = CloseWindowBehavior.Ask,
        BackupBed? backup = null,
        MonitoringTally? tally = null)
    {
        var bed = Create(backup, tally);
        bed.Settings.SetValue(KnownSettings.QuitWhenDone, quitWhenDone);
        bed.Set(closing);
        bed.Jobs.Pending = pending;
        Assert.Equal(HideResult.Hidden, bed.Tray.TryHide());
        return bed;
    }

    private void Finish(TrayBed bed, string type, int done, int failed = 0) =>
        Finish(bed, TrayBed.Job(type, TrayBed.Stage(done, failed, done + failed)));

    private void Finish(TrayBed bed, JobProgress job)
    {
        bed.Progress.Finish(new JobFinishedEventArgs(job, ProcessingJobState.Completed) { Library = session.Current });
        Dispatcher.UIThread.RunJobs();
    }
}
