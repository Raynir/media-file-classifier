using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Maintenance;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Models.DownloadModel;
using MediaFileClassifier.UseCases.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Updates;

/// <summary>
/// Restarts the app into a downloaded update without ever interrupting jobs unasked (E19-S05-T02, D839). The running
/// work is the job queue (import, rescan, analysis, thumbnails), model downloads and library maintenance. With none,
/// Restart now restarts at once; otherwise the user chooses to wait for the jobs, then a 60-second countdown toast
/// restarts, or to pause them, which quits the normal way (running work is queued again and resumes after the restart).
/// The restart is a clean exit (D851): the desktop entry point removes the run marker before the installer restarts.
/// </summary>
public sealed partial class UpdateRestart : IDisposable
{
    /// <summary>
    /// How long the countdown toast waits before restarting.
    /// </summary>
    public static readonly TimeSpan Countdown = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How often the running work is counted while the restart waits for it.
    /// </summary>
    public static readonly TimeSpan JobPoll = TimeSpan.FromSeconds(5);

    private const string CountdownKey = "update.countdown";
    private const string OtherCopyKey = "update.otherCopy";

    private readonly UpdateService service;
    private readonly IJobSystem? jobs;
    private readonly Func<IAppExit> exit;
    private readonly INotificationService notifications;
    private readonly Localizer localizer;
    private readonly TimeProvider clock;
    private readonly Action<Action> post;
    private readonly ModelDownloadActivity? downloads;
    private readonly MaintenanceRunner? maintenance;
    private readonly ILogger log;
    private ITimer? poll;
    private ITimer? tick;
    private NotificationText? countdownText;
    private DateTimeOffset countdownEnds;
    private bool polling;

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateRestart"/> class.
    /// </summary>
    /// <param name="service">The update service.</param>
    /// <param name="exit">Gives the object that quits the app, resolved when needed: it depends on the job system and the main window.</param>
    /// <param name="notifications">Shows the countdown toast.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="clock">The clock, for the waits.</param>
    /// <param name="post">Runs an action on the UI thread; tests run it at once.</param>
    /// <param name="jobs">The job system; without one (a head or test container that has none) no job is pending.</param>
    /// <param name="downloads">Counts the model downloads.</param>
    /// <param name="maintenance">Library maintenance.</param>
    /// <param name="logger">The log.</param>
    public UpdateRestart(
        UpdateService service,
        Func<IAppExit> exit,
        INotificationService notifications,
        Localizer localizer,
        TimeProvider clock,
        Action<Action>? post = null,
        IJobSystem? jobs = null,
        ModelDownloadActivity? downloads = null,
        MaintenanceRunner? maintenance = null,
        ILogger<UpdateRestart>? logger = null)
    {
        this.service = service;
        this.jobs = jobs;
        this.exit = exit;
        this.notifications = notifications;
        this.localizer = localizer;
        this.clock = clock;
        this.post = post ?? (action => UiDispatch.Post(action));
        this.downloads = downloads;
        this.maintenance = maintenance;
        log = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// Gets a value indicating whether the countdown toast is counting down.
    /// </summary>
    public bool IsCountingDown => tick is not null;

    /// <summary>
    /// Counts the running work: pending job items, model downloads and a maintenance task.
    /// </summary>
    /// <returns>How many jobs are running.</returns>
    public async Task<int> CountRunningAsync()
    {
        var pending = jobs is null ? 0 : await jobs.CountPendingAsync().ConfigureAwait(true);
        return pending + (downloads?.Running ?? 0) + (maintenance?.Current is null ? 0 : 1);
    }

    /// <summary>
    /// Restarts now when nothing runs.
    /// </summary>
    /// <returns>The number of running jobs, so the caller can ask how to go on; 0 when the restart has begun, or another copy prevents it.</returns>
    public async Task<int> TryRestartNowAsync()
    {
        var running = await CountRunningAsync().ConfigureAwait(true);
        if (running == 0)
        {
            await RestartAsync().ConfigureAwait(true);
        }

        return running;
    }

    /// <summary>
    /// Pause jobs and restart now: quits the normal way, which stops the jobs and queues their work again, and starts
    /// the new version, where the work resumes. While another copy runs, which the update would close, a message says so
    /// instead and the update stays ready (MFC-1249).
    /// </summary>
    /// <returns>A task that completes when the app is closing, or the exit was cancelled.</returns>
    public async Task RestartAsync()
    {
        StopWaiting();
        if (service.IsAnotherCopyRunning())
        {
            // An answer to the user's own click, so also shown while informational notifications are off.
            notifications.Notify(new Notification(
                localizer.Get("Update_OtherCopyRunning"),
                NotificationSeverity.Warning,
                new NotificationAction(localizer.Get("Update_RestartNow"), UpdateCommands.RestartNow),
                Key: OtherCopyKey,
                AlwaysShow: true));
            return;
        }

        if (!service.RequestRestart())
        {
            return;
        }

        LogRestarting(log, service.Update?.Version);
        bool quitting;
        try
        {
            quitting = await exit().ExitAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            LogExitFailed(log, ex);
            quitting = false;
        }

        if (!quitting)
        {
            // E.g. staged changes the user chose to keep: the app stays, and so does the ready update.
            service.CancelRestart();
        }
    }

    /// <summary>
    /// Restart when jobs finish: watches the running work and, once there is none, shows the countdown toast.
    /// </summary>
    public void WaitForJobs()
    {
        if (polling || IsCountingDown)
        {
            return;
        }

        polling = true;
        service.SetWaitingForJobs(true);
        poll = clock.CreateTimer(_ => post(() => _ = PollAsync()), null, TimeSpan.Zero, JobPoll);
    }

    /// <summary>
    /// Stops waiting and counting down; the update stays ready.
    /// </summary>
    public void StopWaiting()
    {
        polling = false;
        poll?.Dispose();
        poll = null;
        tick?.Dispose();
        tick = null;
        countdownText = null;
        service.SetWaitingForJobs(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        poll?.Dispose();
        tick?.Dispose();
    }

    private async Task PollAsync()
    {
        if (!polling)
        {
            return;
        }

        int running;
        try
        {
            running = await CountRunningAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ObjectDisposedException)
        {
            // The library is closing or busy: ask again at the next poll.
            LogCountFailed(log, ex);
            return;
        }

        if (running > 0 || !polling)
        {
            return;
        }

        polling = false;
        poll?.Dispose();
        poll = null;
        StartCountdown();
    }

    private void StartCountdown()
    {
        countdownEnds = clock.GetUtcNow() + Countdown;
        countdownText = new NotificationText(CountdownMessage(Countdown));

        // Shown even while informational notifications are off: the app is about to restart by itself.
        notifications.Notify(new Notification(
            localizer.Format("Update_Countdown", (int)Countdown.TotalSeconds),
            NotificationSeverity.Info,
            new NotificationAction(localizer.Get("Update_RestartNow"), UpdateCommands.RestartNow),
            Key: CountdownKey,
            AlwaysShow: true,
            Sticky: true)
        {
            LiveMessage = countdownText,

            // × is the countdown's Cancel: back to Ready.
            Closed = () => post(StopWaiting),
        });
        tick = clock.CreateTimer(_ => post(Tick), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private void Tick()
    {
        if (countdownText is not { } text)
        {
            return;
        }

        var left = countdownEnds - clock.GetUtcNow();
        if (left > TimeSpan.Zero)
        {
            text.Value = CountdownMessage(left);
            return;
        }

        tick?.Dispose();
        tick = null;
        _ = FinishCountdownAsync();
    }

    private async Task FinishCountdownAsync()
    {
        // Work that started during the countdown isn't interrupted unasked: wait for it too (D839).
        int running;
        try
        {
            running = await CountRunningAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ObjectDisposedException)
        {
            LogCountFailed(log, ex);
            running = 0;
        }

        if (running > 0)
        {
            StopWaiting();
            WaitForJobs();
            return;
        }

        await RestartAsync().ConfigureAwait(true);
    }

    private string CountdownMessage(TimeSpan left) => localizer.Format("Update_Countdown", (int)Math.Ceiling(left.TotalSeconds));

    [LoggerMessage(Level = LogLevel.Information, Message = "Restarting to apply update {Version}")]
    private static partial void LogRestarting(ILogger logger, string? version);

    [LoggerMessage(Level = LogLevel.Error, Message = "The app couldn't close for the update restart")]
    private static partial void LogExitFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The running jobs couldn't be counted for the update restart")]
    private static partial void LogCountFailed(ILogger logger, Exception exception);
}
