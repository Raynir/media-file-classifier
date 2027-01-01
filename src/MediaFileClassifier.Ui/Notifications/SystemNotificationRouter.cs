using System.Globalization;
using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.UseCases.Common.Notifications;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// Sends notifications to the operating system while the app isn't in front, and takes them back once it is, or once
/// they no longer apply (E15-S03-T02, D1350, D1351). Use it on the UI thread.
/// </summary>
public sealed class SystemNotificationRouter
{
    /// <summary>
    /// The most buttons a notification of the operating system has.
    /// </summary>
    public const int MaxButtons = 2;

    private readonly ISystemNotifications system;
    private readonly IAppPresence presence;
    private readonly ISettingsStore settings;
    private readonly ILibrarySession session;
    private readonly INotificationHistory history;
    private readonly Dictionary<(string Key, string? Library), Guid?> sent = [];

    // The libraries, and "" for the app, of which the operating system has nothing left.
    private readonly HashSet<string> cleared = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemNotificationRouter"/> class.
    /// </summary>
    /// <param name="system">The notifications of the operating system.</param>
    /// <param name="presence">Says whether the app is in front.</param>
    /// <param name="settings">Holds the <see cref="KnownSettings.WindowsNotifications"/> setting.</param>
    /// <param name="session">Holds the open library.</param>
    /// <param name="history">Says which notifications were read.</param>
    /// <param name="post">Runs an action on the UI thread later, or <see langword="null"/> for the Avalonia dispatcher.</param>
    public SystemNotificationRouter(
        ISystemNotifications system,
        IAppPresence presence,
        ISettingsStore settings,
        ILibrarySession session,
        INotificationHistory history,
        Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(presence);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(history);

        this.system = system;
        this.presence = presence;
        this.settings = settings;
        this.session = session;
        this.history = history;

        // Later: a window coming back from the tray is activated before it counts as shown, and asking Windows takes a moment.
        var later = post ?? (action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background));
        presence.Activated += (_, _) => later(ClearIfInFront);
        session.CurrentChanged += (_, _) => later(ClearIfInFront);
        history.Changed += (_, _) => later(TakeBackRead);
    }

    /// <summary>
    /// Gets a value indicating whether the user is looking at the app.
    /// </summary>
    public bool IsAppInFront => presence.State == AppPresenceState.InFront;

    /// <summary>
    /// Gets the buttons of an entry that a notification of the operating system has: those that still work after a restart,
    /// because the notification outlives the app. A click carries the index.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The buttons.</returns>
    public static IReadOnlyList<NotificationAction> ButtonsOf(NotificationEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return [.. entry.Actions.Where(action => action.CanBeSaved).Take(MaxButtons)];
    }

    /// <summary>
    /// Sends a notification to the operating system, if it belongs there.
    /// </summary>
    /// <param name="notification">The notification, as the history keeps it.</param>
    /// <returns>Whether a toast has to show it in the app.</returns>
    public bool Send(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var state = presence.State;

        // The operating system is only asked when it matters.
        var isOn = state != AppPresenceState.InFront && notification.IsKept && settings.Get(KnownSettings.WindowsNotifications)
            && system.Availability == SystemNotificationAvailability.Available;
        var route = NotificationRoute.For(notification, state, isOn);
        if (!route.System)
        {
            if (notification.Key is { } replaced)
            {
                TakeBack(replaced);
            }

            return route.Toast;
        }

        var library = notification.Entry?.Library ?? notification.Library;
        var key = notification.Key ?? (notification.Entry?.Id ?? Guid.NewGuid()).ToString("N", CultureInfo.InvariantCulture);
        if (!system.Show(new SystemNotification(key, notification.Title ?? notification.Message)
            {
                EntryId = notification.Entry?.Id,
                Details = notification.Title is null ? null : notification.Details ?? notification.Message,
                LibraryDirectory = library?.Directory,
                LibraryName = library is null ? null : NameOf(library),
                IsSilent = notification.IsInformational,
                Buttons = notification.Entry is { } entry ? [.. ButtonsOf(entry).Select(action => action.Label)] : [],
            }))
        {
            return true;
        }

        sent[(key, library?.Directory)] = notification.Entry?.Id;
        cleared.Remove(library?.Directory ?? string.Empty);
        return route.Toast;
    }

    /// <summary>
    /// Takes back what this run sent with a key, because it no longer applies.
    /// </summary>
    /// <param name="key">The key of the notifications.</param>
    public void TakeBack(string key) => TakeBackWhere(one => one.Key.Key == key);

    /// <summary>
    /// Shows a notification that only the operating system shows, such as the one that says all work is done. Like the
    /// others, it's taken back when the app comes to the front.
    /// </summary>
    /// <param name="notification">The notification.</param>
    /// <returns><see langword="true"/> if the operating system shows it.</returns>
    public bool Announce(SystemNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);

        if (!settings.Get(KnownSettings.WindowsNotifications)
            || system.Availability != SystemNotificationAvailability.Available
            || !system.Show(notification))
        {
            return false;
        }

        sent[(notification.Key, notification.LibraryDirectory)] = notification.EntryId;
        cleared.Remove(notification.LibraryDirectory ?? string.Empty);
        return true;
    }

    private void TakeBackRead()
    {
        if (sent.Count == 0)
        {
            return;
        }

        var read = history.Entries.Where(entry => entry.IsRead).Select(entry => entry.Id).ToHashSet();
        TakeBackWhere(one => one.Value is { } id && read.Contains(id));
    }

    private void TakeBackWhere(Func<KeyValuePair<(string Key, string? Library), Guid?>, bool> matches)
    {
        foreach (var (one, _) in sent.Where(matches).ToList())
        {
            system.Remove(one.Key, one.Library);
            sent.Remove(one);
        }
    }

    // The bell has them all (D1351). Those of an earlier run go too, of the libraries this copy shows.
    private void ClearIfInFront()
    {
        if (presence.State != AppPresenceState.InFront)
        {
            return;
        }

        foreach (var library in sent.Keys.Select(one => one.Library).Append(session.Current?.Layout.RootDirectory).Append(null).Distinct().ToList())
        {
            if (cleared.Add(library ?? string.Empty))
            {
                system.RemoveAll(library);
            }
        }

        sent.Clear();
    }

    private string NameOf(NotificationLibrary library) =>
        session.Current is { } open && open.Library.Id == library.Id
            ? open.Library.Name
            : Path.GetFileNameWithoutExtension(Path.TrimEndingDirectorySeparator(library.Directory));
}
