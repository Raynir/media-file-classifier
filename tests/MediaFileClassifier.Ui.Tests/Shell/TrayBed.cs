using System.Reflection;
using Avalonia.Controls;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Notifications;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Maintenance;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shell.Tray;
using MediaFileClassifier.Ui.StatusBar;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Notifications;
using MediaFileClassifier.Ui.Tests.Processing;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Models.DownloadModel;
using MediaFileClassifier.UseCases.Monitoring;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// The system tray with a fake icon, for the tests of the tray and of closing the window. Make it inside
/// <see cref="TestApp.RunAsync(Func{Task})"/>.
/// </summary>
internal sealed class TrayBed : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 30, 18, 0, 0, TimeSpan.Zero);

    public TrayBed(LibraryBackupRunner? backups = null, UnsavedChangesGuard? unsaved = null, IShutdownBlocker? blocker = null, ILibrarySession? session = null, INotificationHistory? history = null, MonitoringTally? tally = null)
    {
        Jobs.Resume();
        Feed = new ProgressFeed(Progress, Clock, action => action());
        Pause = new ProcessingPause(Feed, Jobs, action => action());
        LimitStatus = new ProcessingLimitStatus(Limits, Jobs, Feed, Clock, action => action());
        var segment = new ProcessingStatusSegment(Feed, TestLocalizer.EnUs(), jobs: Jobs, pause: Pause, limits: LimitStatus, post: action => action());
        _ = new StatusBarViewModel([segment]);
        var opened = session ?? new FakeBrowserSession(open: false);
        var entries = history ?? new NotificationHistory(new InMemoryNotificationHistoryStore(), opened, Clock, NullLogger<NotificationHistory>.Instance);
        Notifications = new NotificationService(Settings, action => action(), entries);
        var remaining = new RemainingWork(Jobs, null, Work, backups, Restores, Maintenance, Downloads);
        Status = new TrayStatus(TestLocalizer.EnUs(), segment, Pause, Feed, Progress, session, Notifications, backups, Restores, Work, remaining, Settings);
        var results = new JobNotifications(Progress, Notifications, TestLocalizer.EnUs(), tally: tally, settings: Settings);
        Results = results;
        History = entries;
        Router = new SystemNotificationRouter(System, Presence, Settings, opened, entries, action => action());
        var hidden = new HiddenWork(remaining, Pause, Settings, App, Router, results, entries, opened, TestLocalizer.EnUs(), Clock, NullLogger<HiddenWork>.Instance);
        Tray = new WindowTray(Status, Pause, Clock, NullLogger<WindowTray>.Instance, Icon, Settings, hidden);
        Guard = new QuitGuard(
            Jobs,
            Settings,
            TestLocalizer.EnUs(),
            NullLogger<QuitGuard>.Instance,
            unsaved,
            Work,
            blocker,
            Clock,
            backups,
            Restores,
            Tray);
        Window.Closed += (_, _) => IsClosed = true;
        Guard.Attach(Window);
        Window.Show();
    }

    public ManualClock Clock { get; } = new(Start, TimeZoneInfo.Utc);

    public PausedJobSystem Jobs { get; } = new();

    public FakeJobProgress Progress { get; } = new();

    public FakeProcessingLimits Limits { get; } = new();

    public InMemorySettingsStore Settings { get; } = new();

    public FakeSettingsService App { get; } = new();

    public FakeSystemNotifications System { get; } = new();

    public FakeAppPresence Presence { get; } = new();

    public SystemNotificationRouter Router { get; }

    public INotificationHistory History { get; }

    /// <summary>
    /// Gets the notifications about jobs. They only come after <see cref="JobNotifications.Start"/>.
    /// </summary>
    public JobNotifications Results { get; }

    public MaintenanceRunner Maintenance { get; } = new();

    public ModelDownloadActivity Downloads { get; } = new();

    public RestoreActivity Restores { get; } = new();

    public LibraryWorkRegistry Work { get; } = new();

    public FakeTrayIcon Icon { get; } = new();

    public ProgressFeed Feed { get; }

    public ProcessingPause Pause { get; }

    public ProcessingLimitStatus LimitStatus { get; }

    public NotificationService Notifications { get; }

    public TrayStatus Status { get; }

    public WindowTray Tray { get; }

    public QuitGuard Guard { get; }

    public Window Window { get; } = new() { Width = 400, Height = 300, Content = new StackPanel { Children = { new TextBox { Name = "First" }, new TextBox { Name = "Second" } } } };

    public bool IsClosed { get; private set; }

    public static JobProgress Job(string type, StageProgress stage) => new(Id<ProcessingJob>.New(), type, "A job", [stage], null);

    public static StageProgress Stage(int done = 0, int failed = 0, int total = 10) => new("import.fingerprint", total, done, failed, false);

    public void Dispose()
    {
        Tray.Dispose();
        LimitStatus.Dispose();
        Pause.Dispose();
        Feed.Dispose();
    }

    public void Set(CloseWindowBehavior behavior) => Settings.SetValue(KnownSettings.CloseWindow, behavior);

    public void Show(params JobProgress[] jobs)
    {
        Progress.Set(new ProgressSummary(jobs, null));
        Clock.Advance(ProgressFeed.Interval);
    }

    /// <summary>
    /// Closes the window as the app's exit or Windows' shutdown does, which has no public way.
    /// </summary>
    public void Close(WindowCloseReason reason) => typeof(Window)
        .GetMethod("CloseCore", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(Window, [reason, true, false]);
}

/// <summary>
/// A tray icon that only remembers what it shows.
/// </summary>
internal sealed class FakeTrayIcon : ITrayIcon
{
    public event EventHandler? OpenRequested;

    public event EventHandler? PauseRequested;

    public event EventHandler? QuitRequested;

    public event EventHandler? QuitWhenDoneRequested;

    public bool IsAvailable { get; set; } = true;

    public bool ShowFails { get; set; }

    public TrayContent? Shown { get; private set; }

    public int Changes { get; private set; }

    public bool Show(TrayContent content)
    {
        if (ShowFails)
        {
            return false;
        }

        Shown = content;
        Changes++;
        return true;
    }

    public void Hide() => Shown = null;

    public void Open() => OpenRequested?.Invoke(this, EventArgs.Empty);

    public void TogglePause() => PauseRequested?.Invoke(this, EventArgs.Empty);

    public void ToggleQuitWhenDone() => QuitWhenDoneRequested?.Invoke(this, EventArgs.Empty);

    public void Quit() => QuitRequested?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// Answers the question about closing the window.
/// </summary>
internal static class CloseQuestionAnswers
{
    public static void Answer(this CloseQuestionViewModel question, CloseAnswer answer) => (answer switch
    {
        CloseAnswer.Quit => question.QuitCommand,
        CloseAnswer.KeepRunning => question.KeepRunningCommand,
        _ => question.CancelCommand,
    }).Execute(null);
}
