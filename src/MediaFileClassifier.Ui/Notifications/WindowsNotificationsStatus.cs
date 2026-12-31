using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Settings;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// Says below "Show Windows notifications" why Windows shows none (E15-S03, D1352). It is read again whenever a window
/// of the app comes to the front, e.g. back from the Windows settings.
/// </summary>
public sealed class WindowsNotificationsStatus : ISettingStatus
{
    private static readonly Uri WindowsSettings = new("ms-settings:notifications");

    private readonly ISystemNotifications system;
    private readonly Localizer localizer;
    private readonly ILinkLauncher links;

    /// <summary>
    /// Initializes a new instance of the <see cref="WindowsNotificationsStatus"/> class.
    /// </summary>
    /// <param name="system">The notifications of the operating system.</param>
    /// <param name="presence">Says when the app comes to the front.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="links">Opens the Windows settings.</param>
    public WindowsNotificationsStatus(ISystemNotifications system, IAppPresence presence, Localizer localizer, ILinkLauncher links)
    {
        ArgumentNullException.ThrowIfNull(presence);

        this.system = system;
        this.localizer = localizer;
        this.links = links;
        presence.Activated += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public SettingDefinition Setting => KnownSettings.WindowsNotifications;

    /// <inheritdoc />
    public bool CanChange => system.Availability != SystemNotificationAvailability.NotInstalled;

    /// <inheritdoc />
    public string? Text => system.Availability switch
    {
        SystemNotificationAvailability.NotInstalled => localizer.Get("Setting_WindowsNotifications_NotInstalled"),
        SystemNotificationAvailability.TurnedOffInSystem => localizer.Get("Setting_WindowsNotifications_TurnedOff"),
        _ => null,
    };

    /// <inheritdoc />
    public string? LinkLabel => system.Availability == SystemNotificationAvailability.TurnedOffInSystem
        ? localizer.Get("Setting_WindowsNotifications_Open")
        : null;

    /// <inheritdoc />
    public Task OpenLinkAsync() => links.OpenAsync(WindowsSettings);
}
