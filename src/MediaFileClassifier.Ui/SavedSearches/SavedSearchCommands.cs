using MediaFileClassifier.Ui.Commands;

namespace MediaFileClassifier.Ui.SavedSearches;

/// <summary>
/// The commands of saved searches (E09-S09-T02): the Undo of the "Updated" toast.
/// </summary>
/// <param name="manager">Saves and changes saved searches.</param>
public sealed class SavedSearchCommands(SavedSearchManager manager) : ICommandContributor
{
    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Add(new AppCommand(SavedSearchManager.UndoCommandId, CommandGroups.ShortcutOnly, 24, "SavedSearch_Undo", manager.UndoUpdateAsync)
        {
            InContextMenu = false,
            AppliesTo = () => manager.CanUndo,
        });
    }
}
