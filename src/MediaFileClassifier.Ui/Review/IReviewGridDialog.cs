using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Review;

namespace MediaFileClassifier.Ui.Review;

/// <summary>
/// Shows the confirmation before Accept all on this page (E08-S04-T02).
/// </summary>
public interface IReviewGridDialog
{
    /// <summary>
    /// Asks the user to confirm.
    /// </summary>
    /// <param name="confirmation">The confirmation.</param>
    /// <returns><see langword="true"/> if the user chose to accept.</returns>
    Task<bool> AskAsync(AcceptPageConfirmationViewModel confirmation);
}

/// <summary>
/// Shows the confirmation in a modal window over the main window.
/// </summary>
/// <param name="localizer">UI strings.</param>
public sealed class ReviewGridDialog(Localizer localizer) : IReviewGridDialog
{
    /// <inheritdoc />
    public Task<bool> AskAsync(AcceptPageConfirmationViewModel confirmation)
    {
        ArgumentNullException.ThrowIfNull(confirmation);

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return Task.FromResult(false);
        }

        var dialog = new Window
        {
            Title = localizer["ReviewGrid_AcceptPageTitle"],
            Content = confirmation,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        confirmation.Answered += (_, accept) => dialog.Close(accept);
        return dialog.ShowDialog<bool>(owner);
    }
}
