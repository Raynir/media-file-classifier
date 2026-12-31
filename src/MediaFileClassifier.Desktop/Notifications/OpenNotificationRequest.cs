using MediaFileClassifier.Ui.Shell.Tray;

namespace MediaFileClassifier.Desktop.Notifications;

/// <summary>
/// Takes over a clicked Windows notification from the process that Windows started for it.
/// </summary>
/// <param name="notifications">Offers the click to the app.</param>
internal sealed class OpenNotificationRequest(WindowsNotifications notifications) : ICopyRequestHandler
{
    /// <summary>
    /// The request's name.
    /// </summary>
    public const string RequestName = "open-notification";

    /// <inheritdoc />
    public string Name => RequestName;

    /// <inheritdoc />
    public string? Handle(string? argument) => notifications.Offer(NotificationLaunch.Parse(argument), onlyIfLibraryIsOpen: false) ? "opened" : null;
}
