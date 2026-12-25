using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.ViewModels.Libraries;

namespace MediaFileClassifier.Ui.Libraries;

/// <summary>
/// Library ▸ Switch library… (E02-S08), and what the toasts of a switch run.
/// </summary>
/// <param name="switcher">The switcher button and its list.</param>
/// <param name="notices">Holds what the toasts act on.</param>
/// <param name="opener">Opens libraries.</param>
public sealed class LibrarySwitcherCommands(
    Lazy<LibrarySwitcherViewModel> switcher,
    Lazy<LibrarySwitchNotices> notices,
    Lazy<LibraryOpener> opener) : ICommandContributor
{
    /// <summary>Opens the switcher's list.</summary>
    public const string Switch = "library.switch";

    /// <summary>Goes back to the library that was left.</summary>
    public const string SwitchBack = "library.switch-back";

    /// <summary>Lets the waiting metadata import run.</summary>
    public const string ResumeImport = "library.resume-import";

    /// <summary>Puts the removed library back in the list.</summary>
    public const string UndoRemove = "library.undo-remove";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        registry.Add(new AppCommand(Switch, CommandGroups.Library, 105, "Command_SwitchLibrary", () => switcher.Value.OpenList())
        {
            IconKey = "Icon.Library",
            IsVisible = LibraryDialogs.IsSupported,
        });

        // Only the toasts run these.
        registry.Add(new AppCommand(SwitchBack, CommandGroups.Library, 1000, "LibrarySwitch_SwitchBack", SwitchBackAsync) { IsVisible = false });
        registry.Add(new AppCommand(ResumeImport, CommandGroups.Library, 1001, "LibrarySwitch_Resume", () => notices.Value.ResumeImportAsync()) { IsVisible = false });
        registry.Add(new AppCommand(UndoRemove, CommandGroups.Library, 1002, "Switcher_Undo", () => notices.Value.UndoRemoveAsync()) { IsVisible = false });
    }

    private Task SwitchBackAsync() => notices.Value.PreviousDirectory is { } directory
        ? opener.Value.OpenAsync(directory)
        : Task.CompletedTask;
}
