using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.ViewModels.Tags;

namespace MediaFileClassifier.Ui.Tags;

/// <summary>
/// Shows the dialogs of the Tags page.
/// </summary>
public interface ITagDialogs
{
    /// <summary>Shows a dialog and waits for its answer.</summary>
    /// <param name="dialog">The dialog.</param>
    /// <returns><see langword="true"/> when the main button was pressed.</returns>
    Task<bool> ShowAsync(TagDialogViewModel dialog);
}

/// <summary>
/// Shows the dialogs as windows over the main window.
/// </summary>
public sealed class TagDialogs : ITagDialogs
{
    /// <inheritdoc />
    public Task<bool> ShowAsync(TagDialogViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return Task.FromResult(false);
        }

        var window = new Window
        {
            Title = dialog.Title,
            Content = dialog,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        dialog.Answered += (_, confirmed) => window.Close(confirmed);
        return window.ShowDialog<bool>(owner);
    }
}
