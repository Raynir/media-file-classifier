using MediaFileClassifier.Infrastructure.Abstractions.Notifications;

namespace MediaFileClassifier.Testing.Notifications;

/// <summary>
/// Notifications of the operating system that only remembers what it shows.
/// </summary>
public sealed class FakeSystemNotifications : ISystemNotifications
{
    /// <inheritdoc />
    public event EventHandler<SystemNotificationClickedEventArgs>? Clicked;

    /// <inheritdoc />
    public SystemNotificationAvailability Availability { get; set; } = SystemNotificationAvailability.Available;

    /// <inheritdoc />
    public SystemNotificationClick? StartupClick { get; set; }

    /// <summary>Gets or sets a value indicating whether <see cref="Show"/> refuses.</summary>
    public bool Refuses { get; set; }

    /// <summary>Gets what is shown now.</summary>
    public List<SystemNotification> Shown { get; } = [];

    /// <summary>Gets the libraries whose notifications were all taken back, in order.</summary>
    public List<string?> Cleared { get; } = [];

    /// <inheritdoc />
    public bool Show(SystemNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (Refuses)
        {
            return false;
        }

        Remove(notification.Key, notification.LibraryDirectory);
        Shown.Add(notification);
        return true;
    }

    /// <inheritdoc />
    public void Remove(string key, string? libraryDirectory) =>
        Shown.RemoveAll(one => one.Key == key && one.LibraryDirectory == libraryDirectory);

    /// <inheritdoc />
    public void RemoveAll(string? libraryDirectory)
    {
        Cleared.Add(libraryDirectory);
        Shown.RemoveAll(one => one.LibraryDirectory == libraryDirectory);
    }

    /// <summary>
    /// Clicks a notification.
    /// </summary>
    /// <param name="click">What is clicked.</param>
    /// <param name="onlyIfLibraryIsOpen">Whether only a copy with its library open may take it.</param>
    /// <returns>Whether the app took it.</returns>
    public bool Click(SystemNotificationClick click, bool onlyIfLibraryIsOpen = false)
    {
        var args = new SystemNotificationClickedEventArgs(click, onlyIfLibraryIsOpen);
        Clicked?.Invoke(this, args);
        return args.Handled;
    }
}
