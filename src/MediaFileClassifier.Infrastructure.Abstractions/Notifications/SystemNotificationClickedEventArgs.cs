namespace MediaFileClassifier.Infrastructure.Abstractions.Notifications;

/// <summary>
/// Offers a click to this copy of the app. Several copies can run, so it is first offered to the ones that have the
/// notification's library open, and then to any.
/// </summary>
/// <param name="click">What was clicked.</param>
/// <param name="onlyIfLibraryIsOpen">Whether only a copy that has the click's library open may take it.</param>
public sealed class SystemNotificationClickedEventArgs(SystemNotificationClick click, bool onlyIfLibraryIsOpen) : EventArgs
{
    /// <summary>Gets what was clicked.</summary>
    public SystemNotificationClick Click { get; } = click;

    /// <summary>Gets a value indicating whether only a copy that has the click's library open may take it.</summary>
    public bool OnlyIfLibraryIsOpen { get; } = onlyIfLibraryIsOpen;

    /// <summary>
    /// Gets or sets a value indicating whether this copy takes the click. If none does, the app starts once more.
    /// </summary>
    public bool Handled { get; set; }
}
