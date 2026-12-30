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
    /// Opens the panel, or closes it.
    /// </summary>
    public void Toggle() => IsOpen = !IsOpen;
}
