using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Shell.Tray;

/// <summary>
/// Follows the work while the window is hidden: once nothing has been left to do for <see cref="Settling"/>, the
/// operating system says so, and the app quits if the user chose that (E05-S07-T03). Use it on the UI thread.
/// </summary>
/// <param name="remaining">Tells whether anything is left to do.</param>
/// <param name="pause">Tells whether everything is paused.</param>
/// <param name="settings">Holds <see cref="KnownSettings.QuitWhenDone"/>.</param>
/// <param name="app">Remembers that the first notice was shown.</param>
/// <param name="router">Shows the notifications.</param>
/// <param name="results">Tells the results of the jobs.</param>
/// <param name="history">The notification history, whose entries a click opens.</param>
/// <param name="session">The open library.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="clock">The clock.</param>
/// <param name="logger">Logger.</param>
public sealed partial class HiddenWork(
    RemainingWork remaining,
    ProcessingPause pause,
    ISettingsStore settings,
    ISettingsService app,
    SystemNotificationRouter router,
    JobNotifications results,
    INotificationHistory history,
    ILibrarySession session,
    Localizer localizer,
    TimeProvider clock,
    ILogger<HiddenWork> logger)
{
    /// <summary>
    /// How long nothing must be left to do, so that an import and the automatic analysis after it aren't cut in two.
    /// </summary>
    public static readonly TimeSpan Settling = TimeSpan.FromSeconds(30);

    internal const string DoneKey = "work-done";
    internal const string FirstTimeKey = "still-working";

    // Counting the queue costs more the longer it is, and then there's no hurry.
    private static readonly TimeSpan BusyInterval = TimeSpan.FromSeconds(5);

    private WorkTotals totals = new();

    // Counts the times the window was hidden, so that a check that ends later changes nothing; 0 while it shows.
    private int period;
    private int periods;
    private DateTimeOffset since;
    private bool isChecking;
    private bool isFirstCheck;
    private bool hasNews;
    private bool wantedToQuit;
    private bool countFailed;
    private long? nextCheck;
    private long? doneSince;
    private long? quitCountsFrom;

    /// <summary>
    /// Tells whether the app can quit by itself with a way of closing the window.
    /// </summary>
    /// <param name="closing">What closing the window does.</param>
    /// <returns><see langword="true"/> if <see cref="KnownSettings.QuitWhenDone"/> applies.</returns>
    public static bool Applies(CloseWindowBehavior closing) =>
        closing is CloseWindowBehavior.Ask or CloseWindowBehavior.KeepRunningWhileWorkRemains;

    /// <summary>
    /// Starts following the work, when the window is hidden.
    /// </summary>
    public void Begin()
    {
        End();
        period = ++periods;
        since = clock.GetUtcNow();
        isFirstCheck = true;
        hasNews = false;
        wantedToQuit = WantsToQuit();
        nextCheck = doneSince = quitCountsFrom = null;
        totals = new WorkTotals();

        results.Reported += OnReported;
        TellFirstTime();
    }

    /// <summary>
    /// Stops following it, when the window is back.
    /// </summary>
    public void End()
    {
        period = 0;
        results.Reported -= OnReported;
    }

    /// <summary>
    /// Looks at the work, tells when it's done, and decides whether to quit. Call it about once a second.
    /// </summary>
    /// <returns><see langword="true"/> if the app should quit now.</returns>
    public async Task<bool> ShouldQuitAsync()
    {
        if (period == 0 || isChecking || (nextCheck is { } next && clock.GetTimestamp() < next))
        {
            return false;
        }

        var asked = period;
        bool isLeft;
        isChecking = true;
        try
        {
            isLeft = await IsAnyLeftAsync().ConfigureAwait(true);
        }
        finally
        {
            isChecking = false;
        }

        if (period != asked)
        {
            return false;
        }

        // What the user hid the window for is told when it ends, also without a result.
        hasNews |= isFirstCheck && isLeft;
        isFirstCheck = false;
        var now = clock.GetTimestamp();
        nextCheck = isLeft ? now + (long)(BusyInterval.TotalSeconds * clock.TimestampFrequency) : null;
        if (isLeft || pause.IsPaused)
        {
            doneSince = null;
            return false;
        }

        // A result also starts the time again: a short job can begin and end between two checks.
        doneSince ??= now;

        // The user who turns it on after the work is done gets the whole time to change their mind.
        var wantsToQuit = WantsToQuit();
        if (wantsToQuit && !wantedToQuit)
        {
            quitCountsFrom = now;
        }

        wantedToQuit = wantsToQuit;
        if (clock.GetElapsedTime(doneSince.Value, now) < Settling)
        {
            return false;
        }

        if (hasNews)
        {
            hasNews = false;
            TellDone();
        }

        if (!wantsToQuit || (quitCountsFrom is { } from && clock.GetElapsedTime(from, now) < Settling))
        {
            return false;
        }

        // If something keeps the app open after all, it isn't asked again every second.
        doneSince = null;
        LogQuitting();
        return true;
    }

    private bool WantsToQuit() => settings.Get(KnownSettings.QuitWhenDone) && Applies(settings.Get(KnownSettings.CloseWindow));

    private async Task<bool> IsAnyLeftAsync()
    {
        try
        {
            var isLeft = await remaining.IsAnyLeftAsync().ConfigureAwait(true);
            countFailed = false;
            return isLeft;
        }
#pragma warning disable CA1031 // Whatever goes wrong, such as a lost drive, the app must not quit without knowing.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            if (!countFailed)
            {
                countFailed = true;
                LogCountFailed(exception);
            }

            return true;
        }
    }

    // Comes on the UI thread or on a job's.
    private void OnReported(object? sender, WorkTotals result)
    {
        var reported = period;
        Dispatcher.UIThread.Post(() =>
        {
            if (period != reported)
            {
                return;
            }

            totals = totals.Plus(result);
            hasNews = true;
            doneSince = null;
        });
    }

    private void TellDone()
    {
        var library = session.Current;
        var entries = history.Entries
            .Where(entry => entry.At >= since && entry.Library is { } from && from.Id == library?.Library.Id)
            .OrderByDescending(entry => entry.At)
            .ToList();

        // A click carries the entry, which has the button also after the app has quit.
        var failed = totals.Failed > 0 ? entries.Find(entry => FirstButton(entry)?.CommandId == ProcessingCommands.OpenQueue) : null;
        var imported = totals.Imported > 0 ? entries.Find(entry => FirstButton(entry)?.CommandId == JobNotifications.ImportedItemsCommand) : null;
        var target = failed ?? imported;
        router.Announce(new SystemNotification(DoneKey, localizer.Get("SystemNotification_WorkDone"))
        {
            EntryId = (target ?? entries.FirstOrDefault())?.Id,
            Details = results.Describe(totals),
            LibraryDirectory = library?.Layout.RootDirectory,
            LibraryName = library?.Library.Name,
            IsSilent = false,
            Buttons = target is not null && FirstButton(target) is { } button ? [button.Label] : [],
        });
    }

    private static NotificationAction? FirstButton(NotificationEntry entry) => SystemNotificationRouter.ButtonsOf(entry).FirstOrDefault();

    // Once ever, and not used up while Windows can't show it.
    private void TellFirstTime()
    {
        if (app.Current.HiddenNoticeShown || !router.Announce(new SystemNotification(FirstTimeKey, localizer.Get("SystemNotification_StillWorking"))
            {
                Details = localizer.Get("SystemNotification_StillWorking_Details"),
                IsSilent = false,
            }))
        {
            return;
        }

        try
        {
            app.Update(current => current with { HiddenNoticeShown = true });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogNotRemembered(exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The work is done, so the hidden app quits")]
    private partial void LogQuitting();

    [LoggerMessage(Level = LogLevel.Warning, Message = "The remaining work couldn't be counted, so the hidden app goes on running")]
    private partial void LogCountFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The notice about the hidden app couldn't be marked as shown")]
    private partial void LogNotRemembered(Exception exception);
}
