using MediaFileClassifier.Ui.Commands;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// View ▸ Notifications (E15-S02-T02), which opens and closes the panel.
/// </summary>
public sealed class NotificationCommands(NotificationPanelState state) : ICommandContributor
{
    /// <summary>Command ID: open or close the notification panel.</summary>
    public const string Toggle = "view.notifications";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Add(new AppCommand(Toggle, CommandGroups.View, 145, "Command_Notifications", state.Toggle) { IconKey = "Icon.Bell" });
    }
}
