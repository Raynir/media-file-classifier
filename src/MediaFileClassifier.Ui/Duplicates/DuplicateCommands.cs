using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.ViewModels.Duplicates;

namespace MediaFileClassifier.Ui.Duplicates;

/// <summary>
/// The letter keys of the Duplicates view (E12-S03, D591, D1501), as commands so they are in the keymap and the shortcut
/// reference. Their place is around the view only, so they run only from there; they have no menu entry.
/// </summary>
/// <param name="page">The Duplicates view model, created on first use.</param>
public sealed class DuplicateCommands(Lazy<DuplicatesViewModel> page) : ICommandContributor
{
    /// <summary>The Zoom compare command ID (Z).</summary>
    public const string Zoom = "duplicates.zoom";

    /// <summary>The Not duplicates command ID (I).</summary>
    public const string NotDuplicates = "duplicates.not-duplicates";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        registry.Add(new AppCommand(Zoom, CommandGroups.ShortcutOnly, 30, "Duplicates_Zoom", () => page.Value.Comparison.ToggleZoomCommand.Execute(null))
        {
            InContextMenu = false,
        });
        registry.Add(new AppCommand(NotDuplicates, CommandGroups.ShortcutOnly, 31, "Duplicates_NotDuplicates", () => page.Value.IgnoreSelectedCommand.ExecuteAsync(null))
        {
            InContextMenu = false,
        });
    }
}
