using MediaFileClassifier.Ui.Commands;

namespace MediaFileClassifier.Ui.Guide;

/// <summary>
/// Help › Guide (D1506): first in the menu, without a default shortcut.
/// </summary>
public sealed class GuideCommands(Lazy<GuidePresenter> presenter) : ICommandContributor
{
    /// <summary>Command ID: open the guide, or bring it to the front.</summary>
    public const string ShowGuide = "help.guide";

    /// <inheritdoc />
    public void Register(CommandRegistry registry) =>
        registry.Add(new AppCommand(ShowGuide, CommandGroups.Help, HelpOrder.Guide, "Command_Guide", () => presenter.Value.Show())
        {
            IconKey = "Icon.Help",
            InContextMenu = false,
        });
}
