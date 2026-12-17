using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.ViewModels.Setup;

namespace MediaFileClassifier.Ui.Setup;

/// <summary>
/// Adds Help › Setup wizard… (E19-S07-T01, D849), which reruns the setup wizard from Hardware.
/// </summary>
/// <param name="host">Shows the wizard.</param>
public sealed class SetupCommands(SetupWizardHost host) : ICommandContributor
{
    /// <summary>
    /// The command's ID.
    /// </summary>
    public const string ShowSetupWizard = "help.setupWizard";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        // Always available: it needs no library.
        registry.Add(new AppCommand(ShowSetupWizard, CommandGroups.Help, HelpOrder.SetupWizard, "Command_SetupWizard", () => host.Open(SetupWizardMode.Rerun))
        {
            IconKey = "Icon.Memory",
            InContextMenu = false,
        });
    }
}
