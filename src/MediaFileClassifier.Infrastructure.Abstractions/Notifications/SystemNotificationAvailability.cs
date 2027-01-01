namespace MediaFileClassifier.Infrastructure.Abstractions.Notifications;

/// <summary>
/// Whether the operating system shows the app's notifications, and why not (D1352).
/// </summary>
public enum SystemNotificationAvailability
{
    /// <summary>They are shown.</summary>
    Available,

    /// <summary>The system doesn't know this copy of the app: it isn't installed, or its shortcut was deleted.</summary>
    NotInstalled,

    /// <summary>They are turned off in the system's settings, for this app or for all.</summary>
    TurnedOffInSystem,
}
