using CommunityToolkit.Mvvm.ComponentModel;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// Whether the notification panel is open (E15-S02-T02). Apart from the panel's view model, so the command, the bell
/// and the toasts don't need it.
/// </summary>
public sealed partial class NotificationPanelState : ObservableObject
{
    /// <summary>
    /// Gets or sets a value indicating whether the panel is open.
    /// </summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>
    /// Gets the entry that takes the focus when the panel opens, or <see langword="null"/> for the first one.
    /// </summary>
    public Guid? FocusedEntry { get; private set; }

    /// <summary>
    /// Opens the panel with the focus on an entry, also when it is open already.
    /// </summary>
    /// <param name="entry">The entry's ID.</param>
    public void OpenAt(Guid entry)
    {
        IsOpen = false;
        FocusedEntry = entry;
        IsOpen = true;
    }

    /// <summary>
    /// Opens the panel, or closes it.
    /// </summary>
    public void Toggle() => IsOpen = !IsOpen;

    partial void OnIsOpenChanged(bool value)
    {
        if (!value)
        {
            FocusedEntry = null;
        }
    }
}
