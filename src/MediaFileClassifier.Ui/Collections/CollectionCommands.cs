using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// The collection commands (E11-S02): New collection, which the navigation panel's + button and its context menu also run,
/// and Rename and Delete for the collection selected in the navigation panel (F2 and Delete there). They are in no menu;
/// New collection has no default shortcut. All can be rebound in E16-S04.
/// </summary>
/// <param name="manager">Creates collections.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="session">Holds the open library, which New collection needs.</param>
/// <param name="navigation">The navigation panel, whose selected collection Rename and Delete act on.</param>
public sealed class CollectionCommands(CollectionManager manager, Localizer localizer, ILibrarySession session, Func<NavigationPanelViewModel> navigation)
    : ICommandContributor
{
    /// <summary>The ID of New collection.</summary>
    public const string New = "collection.new";

    /// <summary>The ID of Rename for the selected collection.</summary>
    public const string Rename = "collection.rename";

    /// <summary>The ID of Delete for the selected collection.</summary>
    public const string Delete = "collection.delete";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var command = registry.Add(new AppCommand(New, CommandGroups.ShortcutOnly, 20, "Collections_NewEllipsis", async () => await manager.CreateAsync())
        {
            PaletteLabelKey = "Collections_NewEllipsis",
            PaletteGroupKey = "Palette_Collections",
            IconKey = "Icon.Add",
            InContextMenu = false,
            WhyDisabled = () => session.Current is null ? localizer.Get("Command_NoLibraryOpen") : null,
        });
        registry.Add(new AppCommand(Rename, CommandGroups.ShortcutOnly, 21, "Collections_Rename", RenameSelectedAsync)
        {
            PaletteLabelKey = "Palette_RenameCollection",
            PaletteGroupKey = "Palette_Collections",
            InContextMenu = false,
            AppliesTo = () => Selected() is not null,
        });
        registry.Add(new AppCommand(Delete, CommandGroups.ShortcutOnly, 22, "Collections_Delete", DeleteSelectedAsync)
        {
            PaletteLabelKey = "Palette_DeleteCollection",
            PaletteGroupKey = "Palette_Collections",
            InContextMenu = false,
            AppliesTo = () => Selected() is not null,
        });
        session.CurrentChanged += (_, _) => UiDispatch.Post(command.Refresh);
    }

    private async Task RenameSelectedAsync()
    {
        if (Selected() is var (id, entry))
        {
            await manager.RenameAsync(id, entry.Label);
        }
    }

    private async Task DeleteSelectedAsync()
    {
        if (Selected() is var (id, entry))
        {
            await manager.DeleteAsync(id, entry.Label);
        }
    }

    private (Domain.Identity.Id<Domain.Collections.Collection> Id, NavigationEntry Entry)? Selected() =>
        navigation().SelectedItem is NavigationEntry { Scope: CollectionScope scope } entry ? (scope.CollectionId, entry) : null;
}
