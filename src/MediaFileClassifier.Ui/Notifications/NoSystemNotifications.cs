using MediaFileClassifier.Infrastructure.Abstractions.Notifications;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// Stands in on platforms whose head has no <see cref="ISystemNotifications"/>: everything stays in the app.
/// </summary>
public sealed class NoSystemNotifications : ISystemNotifications
{
    /// <inheritdoc />
    public event EventHandler<SystemNotificationClickedEventArgs>? Clicked
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public SystemNotificationAvailability Availability => SystemNotificationAvailability.NotInstalled;

    /// <inheritdoc />
    public SystemNotificationClick? StartupClick => null;

    /// <inheritdoc />
    public bool Show(SystemNotification notification) => false;

    /// <inheritdoc />
    public void Remove(string key, string? libraryDirectory)
    {
    }

    /// <inheritdoc />
    public void RemoveAll(string? libraryDirectory)
    {
    }
}
