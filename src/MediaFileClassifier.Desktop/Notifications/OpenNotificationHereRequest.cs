using MediaFileClassifier.Ui.Shell.Tray;

namespace MediaFileClassifier.Desktop.Notifications;

/// <summary>
/// Like <see cref="OpenNotificationRequest"/>, but only for the copy that has the notification's library open. Asked first.
/// </summary>
/// <param name="notifications">Offers the click to the app.</param>
internal sealed class OpenNotificationHereRequest(WindowsNotifications notifications) : ICopyRequestHandler
{
    /// <summary>
    /// The request's name.
    /// </summary>
    public const string RequestName = "open-notification-here";

    /// <inheritdoc />
    public string Name => RequestName;

    /// <inheritdoc />
    public string? Handle(string? argument) => notifications.Offer(NotificationLaunch.Parse(argument), onlyIfLibraryIsOpen: true) ? "opened" : null;
}
