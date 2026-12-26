using Avalonia.Controls;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Views.Libraries;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// Asks whether to quit while a backup runs, which cancels it (E02-S09).
/// </summary>
internal static class QuitBackupPrompt
{
    /// <summary>
    /// Asks the user.
    /// </summary>
    /// <param name="owner">The main window.</param>
    /// <param name="localizer">UI strings.</param>
    /// <returns><see langword="true"/> to quit. Closing the question another way stays.</returns>
    public static async Task<bool> ShowAsync(Window owner, Localizer localizer)
    {
        var window = new LibraryMessageWindow(localizer["QuitBackup_Message"], localizer["QuitBackup_Stay"], localizer["QuitBackup_Quit"])
        {
            Title = localizer["QuitBackup_Title"],
        };
        return await window.ShowDialog<bool?>(owner) == false;
    }
}
