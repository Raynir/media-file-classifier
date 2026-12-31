using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.UseCases.Common.Notifications;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// Where a notification appears (E15-S03-T02, D1350). The history keeps it in any case.
/// </summary>
/// <param name="Toast">Whether a toast shows it in the app.</param>
/// <param name="System">Whether the operating system shows it.</param>
public readonly record struct NotificationRoute(bool Toast, bool System)
{
    /// <summary>
    /// Work shorter than this ends without a notification of the operating system, unless it failed.
    /// </summary>
    public static readonly TimeSpan ShortWork = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Decides where a notification appears.
    /// </summary>
    /// <param name="notification">The notification.</param>
    /// <param name="presence">Whether the user is looking at the app.</param>
    /// <param name="isSystemOn">Whether the operating system shows the app's notifications and the user wants them.</param>
    /// <returns>Where it appears.</returns>
    public static NotificationRoute For(Notification notification, AppPresenceState presence, bool isSystemOn)
    {
        ArgumentNullException.ThrowIfNull(notification);

        if (!isSystemOn || presence == AppPresenceState.InFront || !notification.IsKept)
        {
            return new(Toast: true, System: false);
        }

        if (!notification.IsInformational)
        {
            return new(Toast: true, System: true);
        }

        // News that must not vanish unseen (D837) waits as a toast too: the system's is taken back with the app in front.
        if (presence == AppPresenceState.Hidden)
        {
            return new(Toast: notification.Sticky, System: false);
        }

        return notification.Duration < ShortWork ? new(Toast: true, System: false) : new(Toast: notification.Sticky, System: true);
    }
}
