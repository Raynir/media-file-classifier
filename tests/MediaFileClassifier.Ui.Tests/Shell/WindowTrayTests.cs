using Avalonia.Controls;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Notifications;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shell.Tray;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Backups;
using MediaFileClassifier.UseCases.Analysis.Pipeline;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using MediaFileClassifier.Ui.Views.Browser;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// Tests for hiding the window to the system tray and back, and for what the icon says (E05-S07-T01).
/// </summary>
public sealed class WindowTrayTests
{
    [Fact]
    public Task Open_BringsTheWindowBackAsItWas_AndTakesTheIconAway() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        var second = (TextBox)((StackPanel)bed.Window.Content!).Children[1];
        second.Focus();
        bed.Window.WindowState = WindowState.Minimized;

        Assert.Equal(HideResult.Hidden, bed.Tray.TryHide());
        Assert.False(bed.Window.IsVisible);
        Assert.Equal(TrayBed.Start, bed.Tray.HiddenSince);

        bed.Icon.Open();

        Assert.True(bed.Window.IsVisible);
        Assert.Equal(WindowState.Normal, bed.Window.WindowState);
        Assert.Equal((400, 300), (bed.Window.Width, bed.Window.Height));
        Assert.True(second.IsFocused);
        Assert.Null(bed.Tray.HiddenSince);
        Assert.Null(bed.Icon.Shown);
    });

    [Fact]
    public Task Open_AfterTheUserMaximizedTheWindow_IsMaximizedAgain() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        bed.Window.WindowState = WindowState.Maximized;
        Assert.Equal(HideResult.Hidden, bed.Tray.TryHide());

        // What Avalonia does on Windows when it shows a window the user maximized.
        bed.Window.Opened += (_, _) => bed.Window.WindowState = WindowState.Normal;
        bed.Icon.Open();

        Assert.Equal(WindowState.Maximized, bed.Window.WindowState);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Open_WhenTheFocusedControlIsGone_FocusesTheList_ButOnlyThen(bool hadFocus) => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        var (grid, _) = ListViewTests.Create(3);
        grid.ActivateAsync().GetAwaiter().GetResult();
        var list = new ThumbnailGridView { DataContext = grid };
        var panel = (StackPanel)bed.Window.Content!;
        panel.Children.Add(list);
        ListViewTests.Settle();
        if (hadFocus)
        {
            panel.Children[0].Focus();
        }

        Assert.Equal(HideResult.Hidden, bed.Tray.TryHide());
        panel.Children.RemoveAt(0);
        bed.Icon.Open();

        Assert.Equal(hadFocus, ListViewTests.Scroller(list).IsFocused);
    });

    [Fact]
    public Task Open_AfterHidingAFullScreenWindow_IsFullScreenAgain() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        bed.Window.WindowState = WindowState.FullScreen;
        Assert.Equal(HideResult.Hidden, bed.Tray.TryHide());

        // What Avalonia does on Windows when it shows a window a window it shows again: the state is lost.
        bed.Window.Opened += (_, _) => bed.Window.WindowState = WindowState.Normal;
        bed.Icon.Open();

        Assert.Equal(WindowState.FullScreen, bed.Window.WindowState);
    });

    [Fact]
    public Task WhileHidden_ResultsStillGoIntoTheHistory_Unread() => TestApp.RunAsync(() =>
    {
        var history = new NotificationHistory(
            new InMemoryNotificationHistoryStore(), new FakeBrowserSession(open: false), new ManualClock(TrayBed.Start), NullLogger<NotificationHistory>.Instance);
        using var bed = new TrayBed(history: history);
        Assert.Equal(HideResult.Hidden, bed.Tray.TryHide());

        bed.Notifications.Notify(new Notification("Backed up", NotificationSeverity.Success) { Kept = true });
        bed.Notifications.Notify(new Notification("Export failed", NotificationSeverity.Error));

        Assert.Equal(["Export failed", "Backed up"], history.Entries.Select(entry => entry.Message));
        Assert.Equal(2, history.UnreadCount);
    });

    [Fact]
    public Task Hide_ClosesTheOtherWindows_AndStaysWhenOneRefuses() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        var refuses = true;
        var settings = new Window();
        settings.Closing += (_, e) => e.Cancel = refuses;
        settings.Show(bed.Window);

        Assert.Equal(HideResult.Refused, bed.Tray.TryHide());
        Assert.True(bed.Window.IsVisible);
        Assert.Null(bed.Icon.Shown);

        refuses = false;
        Assert.Equal(HideResult.Hidden, bed.Tray.TryHide());
        Assert.False(settings.IsVisible);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public Task Hide_WithoutAnIcon_KeepsTheWindow(bool available, bool showFails) => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        bed.Icon.IsAvailable = available;
        bed.Icon.ShowFails = showFails;

        Assert.Equal(HideResult.Unavailable, bed.Tray.TryHide());

        Assert.True(bed.Window.IsVisible);
        Assert.Null(bed.Tray.HiddenSince);
    });

    [Fact]
    public Task Icon_FollowsTheWork_AtMostOnceASecond() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        bed.Show(TrayBed.Job("import", TrayBed.Stage(done: 2)));
        bed.Tray.TryHide();
        Assert.Equal(TrayBadge.Working, bed.Icon.Shown!.Badge);
        Assert.Equal("Media File Classifier\nFingerprinting: 2 of 10", bed.Icon.Shown.ToolTip);
        Assert.Equal(1, bed.Icon.Changes);

        bed.Show(TrayBed.Job("import", TrayBed.Stage(done: 5)));
        Assert.Equal(1, bed.Icon.Changes);
        bed.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal("Fingerprinting: 5 of 10", bed.Icon.Shown!.Status);
        Assert.Equal(2, bed.Icon.Changes);
    });

    [Fact]
    public Task Pause_FromTheMenu_ShowsAtOnce_AndResumes() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        bed.Show(TrayBed.Job("import", TrayBed.Stage()));
        bed.Tray.TryHide();
        Assert.True(bed.Icon.Shown!.CanPause);
        Assert.Equal("Pause all processing", bed.Icon.Shown.PauseLabel);

        bed.Icon.TogglePause();
        Assert.True(bed.Jobs.IsPaused);
        Assert.Equal((TrayBadge.Paused, "Processing paused", "Resume processing"), (bed.Icon.Shown.Badge, bed.Icon.Shown.Status, bed.Icon.Shown.PauseLabel));

        bed.Icon.TogglePause();
        Assert.False(bed.Jobs.IsPaused);
        Assert.Equal(TrayBadge.Working, bed.Icon.Shown.Badge);
    });

    [Fact]
    public Task IconThatFailsWhileHidden_BringsTheWindowBack() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        bed.Tray.TryHide();

        bed.Icon.ShowFails = true;
        bed.Show(TrayBed.Job("import", TrayBed.Stage()));
        bed.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.True(bed.Window.IsVisible);
        Assert.Null(bed.Tray.HiddenSince);
    });

    [Fact]
    public Task Dialog_OfWorkThatEndsWhileHidden_WaitsForTheWindow() => TestApp.RunAsync(async () =>
    {
        using var bed = new TrayBed();
        bed.Tray.TryHide();
        var dialog = new Window();

        var answer = dialog.ShowDialogOnceVisibleAsync<bool>(bed.Window);
        Assert.False(dialog.IsVisible);
        bed.Icon.Open();

        await TestWait.UntilAsync(() => dialog.IsVisible, () => "the dialog didn't open");
        dialog.Close(true);
        Assert.True(await answer);

        // Without the window coming back there is nobody to answer.
        bed.Tray.TryHide();
        var unseen = new Window().ShowDialogOnceVisibleAsync<bool>(bed.Window);
        bed.Set(CloseWindowBehavior.Quit);
        bed.Icon.Quit();
        Assert.False(await unseen);
    });

    [Fact]
    public Task WorkOfAPausedAiPool_HasThePausedBadge() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        bed.Jobs.PausePool(ResourcePool.Ai);
        bed.Show(TrayBed.Job(AnalysisStages.AnalysisJob, new StageProgress(AnalysisStages.Item, 148, 0, 0, false)));

        bed.Tray.TryHide();

        Assert.Equal(TrayBadge.Paused, bed.Icon.Shown!.Badge);
    });

    [Fact]
    public Task ItemsThatFailInSeveralStages_CountOnce() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        bed.Tray.TryHide();
        var stage = TrayBed.Stage(done: 0, failed: 12, total: 12);
        bed.Progress.Finish(new JobFinishedEventArgs(new JobProgress(Id<ProcessingJob>.New(), "import", "A job", [stage, stage], null), ProcessingJobState.Completed));

        bed.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal("Done. 12 items failed.", bed.Icon.Shown!.Status);
    });

    [Fact]
    public Task WorkThatWaitsForTheSchedule_HasThePausedBadge() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        bed.Show(TrayBed.Job(AnalysisStages.AnalysisJob, new StageProgress(AnalysisStages.Item, 148, 0, 0, false)));
        bed.Limits.Set(ProcessingLevel.PauseAi, ProcessingLimitReason.Battery);
        bed.Clock.Advance(TimeSpan.FromSeconds(1));

        bed.Tray.TryHide();

        Assert.Equal(TrayBadge.Paused, bed.Icon.Shown!.Badge);
        Assert.Contains("148 items", bed.Icon.Shown.Status, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData(null, "Ready")]
    [InlineData(0, "All work is done")]
    [InlineData(1, "Done. 1 item failed.")]
    [InlineData(12, "Done. 12 items failed.")]
    public Task NothingLeft_SaysHowItEnded(int? failed, string expected) => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        bed.Tray.TryHide();
        if (failed is { } count)
        {
            bed.Progress.Finish(new JobFinishedEventArgs(TrayBed.Job("import", TrayBed.Stage(done: 20 - count, failed: count, total: 20)), ProcessingJobState.Completed));
        }

        bed.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal((TrayBadge.None, expected), (bed.Icon.Shown!.Badge, bed.Icon.Shown.Status));
        Assert.False(bed.Icon.Shown.CanPause);
    });

    [Fact]
    public Task Backup_ShowsAsWork() => TestApp.RunAsync(() =>
    {
        var backup = new BackupBed();
        using var bed = new TrayBed(backup.Runner);
        _ = backup.Runner.StartAsync("Photos", BackupBed.Folder, false);

        bed.Tray.TryHide();

        Assert.Equal((TrayBadge.Working, "Backing up the library"), (bed.Icon.Shown!.Badge, bed.Icon.Shown.Status));
    });

    [Theory]
    [InlineData(NotificationSeverity.Error, true)]
    [InlineData(NotificationSeverity.Warning, true)]
    [InlineData(NotificationSeverity.Success, false)]
    public Task Attention_ShowsForErrorsThatCameWhileHidden_AndClearsWhenOpened(NotificationSeverity severity, bool expected) => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        bed.Notifications.Notify(new Notification("Before", severity));
        bed.Tray.TryHide();
        Assert.Equal(TrayBadge.None, bed.Icon.Shown!.Badge);

        bed.Notifications.Notify(new Notification("While hidden", severity));
        bed.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(expected ? TrayBadge.Attention : TrayBadge.None, bed.Icon.Shown!.Badge);

        bed.Icon.Open();
        bed.Tray.TryHide();
        Assert.Equal(TrayBadge.None, bed.Icon.Shown!.Badge);
    });

    [Fact]
    public Task ToolTip_IsCutToTheSystemsLimit() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        bed.Show(new JobProgress(Id<ProcessingJob>.New(), "import", new string('x', 200), [], null));

        bed.Tray.TryHide();

        Assert.Equal(TrayStatus.MaxToolTipLength, bed.Icon.Shown!.ToolTip.Length);
        Assert.EndsWith("…", bed.Icon.Shown.ToolTip, StringComparison.Ordinal);
    });

    [Fact]
    public Task SecondStart_BringsOnlyAHiddenWindowBack() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        var since = new HiddenSinceRequest(bed.Tray);
        var show = new ShowHiddenWindowRequest(bed.Tray);

        // A visible window: the second copy opens as before.
        Assert.Null(since.Handle(null));
        Assert.Null(show.Handle(null));

        bed.Tray.TryHide();
        Assert.Equal(TrayBed.Start.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture), since.Handle(null));
        Assert.NotNull(show.Handle(null));
        Assert.True(bed.Window.IsVisible);

        // An app that quits can't take the user back.
        bed.Tray.TryHide();
        bed.Tray.IsQuitting = true;
        Assert.Null(since.Handle(null));
        Assert.Null(show.Handle(null));
        Assert.False(bed.Window.IsVisible);
    });
}
