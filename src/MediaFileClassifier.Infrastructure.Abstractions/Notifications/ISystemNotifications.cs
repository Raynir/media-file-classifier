namespace MediaFileClassifier.Infrastructure.Abstractions.Notifications;

/// <summary>
/// Notifications that the operating system shows, also when the app isn't in front (E15-S03, D1350 to D1353). Which
/// notifications go there is decided by the caller. The members can be called from any thread and don't throw.
/// </summary>
public interface ISystemNotifications
{
    /// <summary>
    /// A notification was clicked while this copy of the app runs. Raised on the UI thread; the app may take the foreground.
    /// Say at once whether this copy takes it and open things afterwards: after five seconds another copy is asked.
    /// </summary>
    event EventHandler<SystemNotificationClickedEventArgs>? Clicked;

    /// <summary>
    /// Gets whether the system shows notifications now. The user can change it in the system's settings at any time.
    /// </summary>
    SystemNotificationAvailability Availability { get; }

    /// <summary>
    /// Gets the click that started this copy of the app, or <see langword="null"/>. <see cref="Clicked"/> isn't raised for it.
    /// </summary>
    SystemNotificationClick? StartupClick { get; }

    /// <summary>
    /// Shows a notification, instead of an earlier one of the same library with the same key.
    /// </summary>
    /// <param name="notification">The notification.</param>
    /// <returns><see langword="false"/> when the system refused it, so it has to be shown in the app.</returns>
    bool Show(SystemNotification notification);

    /// <summary>
    /// Takes a notification back, also one of an earlier run.
    /// </summary>
    /// <param name="key">Its key.</param>
    /// <param name="libraryDirectory">Its library's folder, or <see langword="null"/> for one of the app.</param>
    void Remove(string key, string? libraryDirectory);

    /// <summary>
    /// Takes back all notifications of a library, or of the app, also those of earlier runs.
    /// </summary>
    /// <param name="libraryDirectory">The library's folder, or <see langword="null"/> for those of the app.</param>
    void RemoveAll(string? libraryDirectory);
}
