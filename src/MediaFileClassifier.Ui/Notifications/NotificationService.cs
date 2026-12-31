using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Common.Notifications;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// Takes notifications from any thread (E15-S01-T01), drops informational ones while the user turned them off (D435:
/// errors and warnings always show), adds the kept ones to the history, shown or not (D1345), and hands the rest to the toast host on the UI thread.
/// </summary>
/// <param name="settings">Holds the <see cref="KnownSettings.InformationalNotifications"/> setting.</param>
/// <param name="post">Runs an action on the UI thread, or <see langword="null"/> for the Avalonia dispatcher.</param>
/// <param name="history">Keeps the results and problems, or <see langword="null"/> for none.</param>
/// <param name="router">Sends notifications to the operating system while the app isn't in front, or <see langword="null"/> to only show toasts.</param>
public sealed class NotificationService(
    ISettingsStore settings,
    Action<Action>? post = null,
    INotificationHistory? history = null,
    SystemNotificationRouter? router = null)
    : INotificationService
{
    private readonly Action<Action> post = post ?? (action =>
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    });

    /// <summary>
    /// Raised on the UI thread for every notification that is to be shown.
    /// </summary>
    public event EventHandler<Notification>? Raised;

    /// <summary>
    /// Raised with the key of toasts that no longer apply.
    /// </summary>
    public event EventHandler<string>? Dismissed;

    /// <summary>
    /// Takes back the toasts raised with a key, e.g. when what they offer no longer applies.
    /// </summary>
    /// <param name="key">The key of the notifications.</param>
    public void Dismiss(string key)
    {
        history?.Withdraw(key);
        post(() =>
        {
            router?.TakeBack(key);
            Dismissed?.Invoke(this, key);
        });
    }

    /// <summary>
    /// Marks a notification as read in the history, when the user closed it or used its button (D1347).
    /// </summary>
    /// <param name="notification">The notification, as it was raised.</param>
    public void MarkRead(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);

        if (notification.Entry is { } entry)
        {
            history?.MarkRead(entry.Id);
        }
    }

    /// <inheritdoc />
    public void Notify(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);

        if (notification.IsSeen && router is not null)
        {
            // A dialog tells it only to a user who looks at the app, which the UI thread knows.
            post(() => Deliver(notification with { IsSeen = router.IsAppInFront }));
        }
        else
        {
            Deliver(notification);
        }
    }

    private void Deliver(Notification notification)
    {
        // Before the setting is looked at: a result that makes no toast is still in the history.
        if (notification.IsKept && history is not null)
        {
            notification = history.Add(notification);
        }

        // The dialog on screen has told it.
        if (notification.IsSeen)
        {
            return;
        }

        if (notification.IsInformational && !notification.AlwaysShow && !settings.Get(KnownSettings.InformationalNotifications))
        {
            return;
        }

        post(() =>
        {
            if (router is null || router.Send(notification))
            {
                Raised?.Invoke(this, notification);
            }
            else if (notification.Key is { } key)
            {
                // No toast shows it, but what an earlier one said doesn't apply any more.
                Dismissed?.Invoke(this, key);
            }
        });
    }
}
