using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Settings;

namespace MediaFileClassifier.Ui.Settings;

/// <summary>
/// Shows the confirmation before the app data is removed (MFC-865). Tests replace it to answer for the user.
/// </summary>
public interface IRemoveAppDataDialog
{
    /// <summary>
    /// Asks the user to confirm.
    /// </summary>
    /// <param name="confirmation">The confirmation.</param>
    /// <returns><see langword="true"/> if the user chose to remove the data and close the app.</returns>
    Task<bool> AskAsync(RemoveAppDataConfirmationViewModel confirmation);
}

/// <summary>
/// Shows the confirmation in a modal window over the main window, as the other confirmations are.
/// </summary>
/// <param name="localizer">UI strings.</param>
public sealed class RemoveAppDataDialog(Localizer localizer) : IRemoveAppDataDialog
{
    /// <inheritdoc />
    public Task<bool> AskAsync(RemoveAppDataConfirmationViewModel confirmation)
    {
        ArgumentNullException.ThrowIfNull(confirmation);

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return Task.FromResult(false);
        }

        var dialog = new Window
        {
            Title = localizer["AppData_ConfirmTitle"],
            Content = confirmation,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        confirmation.Answered += (_, remove) => dialog.Close(remove);
        return dialog.ShowDialog<bool>(owner);
    }
}
