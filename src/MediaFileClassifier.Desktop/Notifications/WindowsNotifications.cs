using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Paths;
using Microsoft.Extensions.Logging;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace MediaFileClassifier.Desktop.Notifications;

/// <summary>
/// The Windows notifications of the installed app (E15-S03, D1350 to D1353).
/// </summary>
internal sealed partial class WindowsNotifications : ISystemNotifications, IDisposable
{
    // Windows has no settings for an app before its first notification.
    private const int ElementNotFound = unchecked((int)0x80070490);

    private readonly string dataDirectory;
    private readonly string? chosenDataDirectory;
    private readonly NotificationIdentity? identity;
    private readonly ILogger<WindowsNotifications> logger;
    private readonly Lazy<ToastNotifier>? notifier;
    private readonly bool? hasForeground;
    private int hasLoggedRefusal;
    private volatile bool hasNoShortcut;

    /// <summary>
    /// Initializes a new instance of the <see cref="WindowsNotifications"/> class.
    /// </summary>
    /// <param name="paths">The app's folders.</param>
    /// <param name="start">How this copy was started.</param>
    /// <param name="logger">Logger.</param>
    public WindowsNotifications(IAppPaths paths, NotificationStart start, ILogger<WindowsNotifications> logger)
    {
        dataDirectory = paths.DataDirectory;
        chosenDataDirectory = string.Equals(dataDirectory, new AppPaths().DataDirectory, StringComparison.OrdinalIgnoreCase) ? null : dataDirectory;
        identity = start.Identity;
        hasForeground = start.Foreground?.IsHeld;
        this.logger = logger;
        StartupClick = start.Launch?.ToClick();

        // A failure isn't kept: the notification service of Windows can be back for the next one.
        notifier = identity is null
            ? null
            : new(() => ToastNotificationManager.CreateToastNotifier(identity.AppId), LazyThreadSafetyMode.PublicationOnly);
    }

    /// <inheritdoc />
    public event EventHandler<SystemNotificationClickedEventArgs>? Clicked;

    /// <inheritdoc />
    public SystemNotificationClick? StartupClick { get; }

    /// <inheritdoc />
    public SystemNotificationAvailability Availability
    {
        get
        {
            if (notifier is null || hasNoShortcut)
            {
                return SystemNotificationAvailability.NotInstalled;
            }

            try
            {
                return notifier.Value.Setting == NotificationSetting.Enabled
                    ? SystemNotificationAvailability.Available
                    : SystemNotificationAvailability.TurnedOffInSystem;
            }
            catch (Exception exception) when (NotificationRegistration.IsExpected(exception))
            {
                if (exception.HResult != ElementNotFound)
                {
                    LogRefusedOnce(exception);
                }

                // Showing one tells; a refused one is shown in the app.
                return SystemNotificationAvailability.Available;
            }
        }
    }

    /// <summary>
    /// Registers the app for clicks in the background, which reads the disk. Without it Windows still shows notifications.
    /// </summary>
    /// <returns>Ends when it is done.</returns>
    public Task RegisterAsync() => Task.Run(() =>
    {
        if (identity is null || Environment.ProcessPath is not { } executable)
        {
            return;
        }

        if (StartupClick is { } click)
        {
            LogStartedByClick(click.EntryId, click.Button, hasForeground);
        }

        try
        {
            if (!new NotificationRegistration(identity).Register(executable, createShortcut: identity == NotificationIdentity.Test))
            {
                hasNoShortcut = true;
                LogNoShortcut();
            }
        }
        catch (Exception exception) when (NotificationRegistration.IsExpected(exception))
        {
            LogNotRegistered(exception);
        }
    });

    /// <inheritdoc />
    public bool Show(SystemNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (Availability != SystemNotificationAvailability.Available)
        {
            return false;
        }

        try
        {
            var xml = new XmlDocument();
            xml.LoadXml(ToastContent.ToXml(notification, chosenDataDirectory));
            notifier!.Value.Show(new ToastNotification(xml)
            {
                Tag = ToastContent.Tag(notification.Key),
                Group = ToastContent.Group(dataDirectory, notification.LibraryDirectory),
            });
            return true;
        }
        catch (Exception exception) when (NotificationRegistration.IsExpected(exception) || exception is ArgumentException)
        {
            LogRefusedOnce(exception);
            return false;
        }
    }

    /// <inheritdoc />
    public void Remove(string key, string? libraryDirectory) => ChangeHistory((history, appId) =>
        history.Remove(ToastContent.Tag(key), ToastContent.Group(dataDirectory, libraryDirectory), appId));

    /// <inheritdoc />
    public void RemoveAll(string? libraryDirectory) => ChangeHistory((history, appId) =>
        history.RemoveGroup(ToastContent.Group(dataDirectory, libraryDirectory), appId));

    /// <summary>
    /// Offers a click, which another process of the app received, to this copy.
    /// </summary>
    /// <param name="launch">The click.</param>
    /// <param name="onlyIfLibraryIsOpen">Whether only a copy with its library open may take it.</param>
    /// <returns><see langword="true"/> when this copy took it.</returns>
    public bool Offer(NotificationLaunch launch, bool onlyIfLibraryIsOpen)
    {
        var args = new SystemNotificationClickedEventArgs(launch.ToClick(), onlyIfLibraryIsOpen);
        Clicked?.Invoke(this, args);
        return args.Handled;
    }

    /// <inheritdoc />
    public void Dispose() => Clicked = null;

    private void ChangeHistory(Action<ToastNotificationHistory, string> change)
    {
        if (identity is null)
        {
            return;
        }

        try
        {
            change(ToastNotificationManager.History, identity.AppId);
        }
        catch (Exception exception) when (NotificationRegistration.IsExpected(exception))
        {
            if (exception.HResult != ElementNotFound)
            {
                LogNotRemoved(exception);
            }
        }
    }

    private void LogRefusedOnce(Exception exception)
    {
        if (Interlocked.Exchange(ref hasLoggedRefusal, 1) == 0)
        {
            LogRefused(exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Windows refused a notification; it is shown in the app. Not logged again in this run")]
    private partial void LogRefused(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "A notification couldn't be taken back from Windows")]
    private partial void LogNotRemoved(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Clicking a Windows notification can't start the app: registering it failed")]
    private partial void LogNotRegistered(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The app has no Start menu shortcut, so its notifications stay in the app")]
    private partial void LogNoShortcut();

    [LoggerMessage(Level = LogLevel.Information, Message = "Started by a click on a Windows notification (entry {Entry}, button {Button}, in front {Foreground})")]
    private partial void LogStartedByClick(Guid? entry, int? button, bool? foreground);
}
