using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Views.Libraries;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;

namespace MediaFileClassifier.Ui.Libraries;

/// <summary>
/// "Switch library?" (E02-S08): one line for each kind of work that would be lost. Stay is the default and Esc.
/// </summary>
internal static class SwitchLibraryPrompt
{
    /// <summary>
    /// The dialog's lines, in a fixed order.
    /// </summary>
    /// <param name="status">The work that would be lost.</param>
    /// <returns>The text.</returns>
    internal static string Message(LeaveLibraryStatus status) => string.Join(
        Environment.NewLine,
        status.LostWork.Distinct().Order().Select(kind => Localizer.Current.Get("SwitchLibrary_" + kind)));

    /// <summary>
    /// Asks whether to lose the work.
    /// </summary>
    /// <param name="status">The work that would be lost.</param>
    /// <returns><see langword="true"/> to switch. Without a desktop window there's nobody to ask, so it switches.</returns>
    internal static async Task<bool> ShowAsync(LeaveLibraryStatus status)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return true;
        }

        var window = new LibraryMessageWindow(Message(status), Localizer.Current.Get("SwitchLibrary_Stay"), Localizer.Current.Get("SwitchLibrary_Switch"))
        {
            Title = Localizer.Current.Get("SwitchLibrary_Title"),
        };

        // Stay is the first button. Closing the window another way stays too: only Switch answers false.
        return await window.ShowDialog<bool?>(owner) == false;
    }
}
