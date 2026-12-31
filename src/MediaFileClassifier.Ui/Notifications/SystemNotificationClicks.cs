using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shell.Tray;
using MediaFileClassifier.Ui.Updates;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// Follows a click on a notification of the operating system (E15-S03-T02, D1351): the app comes to the front, opens the
/// notification's library and its view, and marks the entry as read. A click comes from outside the app, so only what
/// the history says about its entry is used. Use it on the UI thread.
/// </summary>
public sealed partial class SystemNotificationClicks
{
    // The buttons whose view the notification itself opens too. Anything else opens the notification panel.
    private static readonly HashSet<string> Views =
        [NavigationCommands.ShowRecentlyImported, NavigationCommands.ShowNewSuggestions, ProcessingCommands.OpenQueue, UpdateCommands.View];

    private static readonly TimeSpan HistoryWait = TimeSpan.FromSeconds(5);

    private readonly ISystemNotifications system;
    private readonly IAppPresence presence;
    private readonly WindowTray tray;
    private readonly ILibrarySession session;
    private readonly INotificationHistory history;
    private readonly LibraryOpener opener;
    private readonly NotificationPanelState panel;
    private readonly NotificationActionRunner actions;
    private readonly TimeProvider clock;
    private readonly ILogger<SystemNotificationClicks> logger;
    private Task started = Task.CompletedTask;
    private int latest;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemNotificationClicks"/> class, which takes the clicks from now on.
    /// </summary>
    /// <param name="system">Raises the clicks.</param>
    /// <param name="presence">Brings the app to the front.</param>
    /// <param name="tray">Says whether the app is quitting.</param>
    /// <param name="session">Holds the open library.</param>
    /// <param name="history">Holds the entries.</param>
    /// <param name="opener">Opens the notification's library.</param>
    /// <param name="panel">Opens the notification panel.</param>
    /// <param name="actions">Runs the buttons.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="logger">Logger.</param>
    public SystemNotificationClicks(
        ISystemNotifications system,
        IAppPresence presence,
        WindowTray tray,
        ILibrarySession session,
        INotificationHistory history,
        LibraryOpener opener,
        NotificationPanelState panel,
        NotificationActionRunner actions,
        TimeProvider clock,
        ILogger<SystemNotificationClicks> logger)
    {
        ArgumentNullException.ThrowIfNull(system);

        this.system = system;
        this.presence = presence;
        this.tray = tray;
        this.session = session;
        this.history = history;
        this.opener = opener;
        this.panel = panel;
        this.actions = actions;
        this.clock = clock;
        this.logger = logger;
        system.Clicked += OnClicked;
    }

    /// <summary>
    /// Gets the last click's work, which tests wait for.
    /// </summary>
    internal Task Following { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Finds the library of the click that started the app, which opens instead of the last one.
    /// </summary>
    /// <returns>Its folder, or <see langword="null"/> when no click started the app or its entry is gone or about the app.</returns>
    public async Task<string?> FindStartupLibraryAsync() =>
        system.StartupClick is { } click && await FindAsync(click) is { } entry && entry.Library is { Directory.Length: > 0 } library ? library.Directory : null;

    /// <summary>
    /// Follows the click that started the app, if one did, once the app has started. Later clicks wait for that too.
    /// </summary>
    /// <param name="startup">Completes when the startup has opened its library, or failed to.</param>
    /// <returns>A task that completes when the click was followed.</returns>
    public Task StartAfterAsync(Task startup)
    {
        started = startup;
        return system.StartupClick is { } click ? Following = FollowAsync(click, ++latest, isStartup: true) : Task.CompletedTask;
    }

    private void OnClicked(object? sender, SystemNotificationClickedEventArgs e)
    {
        if (tray.IsQuitting || (e.OnlyIfLibraryIsOpen && !IsOpen(e.Click.LibraryDirectory)))
        {
            return;
        }

        // At once: the sender waits, and starts another copy if nobody takes the click.
        e.Handled = true;
        var click = e.Click;
        var number = ++latest;
        Dispatcher.UIThread.Post(() => Following = FollowAsync(click, number, isStartup: false));
    }

    private async Task FollowAsync(SystemNotificationClick click, int number, bool isStartup)
    {
        try
        {
            var entry = await FindAsync(click);
            var buttons = entry is null ? [] : SystemNotificationRouter.ButtonsOf(entry);
            var button = click.Button is { } index && index >= 0 && index < buttons.Count ? buttons[index] : null;
            if (entry is not null && button?.FilePath is not null)
            {
                // The file manager comes to the front, not the app.
                history.MarkRead(entry.Id, entry.Library);
                await actions.RunAsync(button);
                return;
            }

            // The window of a copy that a click started comes to the front by itself.
            if (!isStartup)
            {
                presence.BringToFront();
            }

            await WhenStartedAsync();
            await presence.WhenNoDialogAsync();

            // Only the last of several clicks opens something.
            if (entry is null || number != latest || !await OpenLibraryAsync(entry.Library, mayOpen: !isStartup) || number != latest)
            {
                return;
            }

            await WhenEntryShowsAsync(entry.Id);
            if (number != latest || !IsShown(entry.Library))
            {
                return;
            }

            history.MarkRead(entry.Id);
            if ((button ?? buttons.FirstOrDefault(one => Views.Contains(one.CommandId))) is { } view)
            {
                await actions.RunAsync(view);
            }
            else
            {
                panel.OpenAt(entry.Id);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Nothing waits for this task, so it mustn't throw.
            LogFailed(exception);
        }
    }

    private async Task<NotificationEntry?> FindAsync(SystemNotificationClick click)
    {
        try
        {
            return click.EntryId is { } id ? await history.FindAsync(id) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogFailed(exception);
            return null;
        }
    }

    private async Task WhenStartedAsync()
    {
        try
        {
            await started;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Reported where the library opens; the click can still open its own.
            LogStartupFailed(exception);
        }
    }

    private async Task<bool> OpenLibraryAsync(NotificationLibrary? library, bool mayOpen)
    {
        if (library is null)
        {
            return true;
        }

        // While another library opens, or may still open, the session can hold the one it replaces.
        await opener.WhenAttemptsEndAsync();
        await WhenNotOpeningAsync();
        if (!IsShown(library) && mayOpen && library.Directory.Length > 0)
        {
            // It asks about unsaved edits and running work, and says why a library can't be opened.
            await opener.OpenAsync(library.Directory);
        }

        // The shell shows a new library's browser first, which would replace the view.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        return IsShown(library);
    }

    private bool IsShown(NotificationLibrary? library) => library is null || session.Current?.Library.Id == library.Id;

    private async Task WhenNotOpeningAsync()
    {
        while (opener.IsOpening)
        {
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChanged(object? sender, EventArgs e) => changed.TrySetResult();
            opener.IsOpeningChanged += OnChanged;
            await changed.Task;
            opener.IsOpeningChanged -= OnChanged;
        }
    }

    // The history of a library that just opened is read in the background.
    private async Task WhenEntryShowsAsync(Guid id)
    {
        var shows = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check(object? sender, EventArgs e)
        {
            if (history.Entries.Any(entry => entry.Id == id))
            {
                shows.TrySetResult();
            }
        }

        history.Changed += Check;
        try
        {
            Check(null, EventArgs.Empty);
            await shows.Task.WaitAsync(HistoryWait, clock);
        }
        catch (TimeoutException)
        {
            // Removed meanwhile: the view opens all the same.
        }
        finally
        {
            history.Changed -= Check;
        }
    }

    private bool IsOpen(string? directory) =>
        directory is not null && session.Current is { } open
        && string.Equals(Path.TrimEndingDirectorySeparator(directory), Path.TrimEndingDirectorySeparator(open.Layout.RootDirectory), StringComparison.OrdinalIgnoreCase);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't follow a click on a notification")]
    private partial void LogFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The startup failed before a clicked notification was opened")]
    private partial void LogStartupFailed(Exception exception);
}
