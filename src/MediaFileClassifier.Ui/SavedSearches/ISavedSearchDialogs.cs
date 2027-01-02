using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.SavedSearches;

/// <summary>
/// Shows the dialogs of saved searches (E09-S09-T02): the rename dialog and the delete confirmation. Tests replace it.
/// </summary>
public interface ISavedSearchDialogs
{
    /// <summary>
    /// Shows the name dialog until the user saves or cancels.
    /// </summary>
    /// <param name="name">The dialog.</param>
    /// <returns>Whether it was saved.</returns>
    Task<bool> ShowNameAsync(SavedSearchNameViewModel name);

    /// <summary>
    /// Asks whether to delete a saved search.
    /// </summary>
    /// <param name="confirmation">The question.</param>
    /// <returns>Whether to delete it.</returns>
    Task<bool> ConfirmDeleteAsync(DeleteSavedSearchViewModel confirmation);
}

/// <summary>
/// Shows the saved-search dialogs as small modal windows over the main window, like the collections' ones.
/// </summary>
/// <param name="localizer">UI strings.</param>
public sealed class SavedSearchDialogs(Localizer localizer) : ISavedSearchDialogs
{
    /// <inheritdoc />
    public Task<bool> ShowNameAsync(SavedSearchNameViewModel name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Create(name, name.Title) is not var (window, owner))
        {
            return Task.FromResult(false);
        }

        // The view takes the width it is given: this dialog's, or the narrower one of the Save search flyout.
        window.SizeToContent = SizeToContent.Height;
        window.Width = owner.FindResource("Size.Dialog.Width") is double width ? width : window.Width;
        name.Answered += (_, saved) => window.Close(saved);
        return window.ShowDialog<bool>(owner);
    }

    /// <inheritdoc />
    public Task<bool> ConfirmDeleteAsync(DeleteSavedSearchViewModel confirmation)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        if (Create(confirmation, localizer["SavedSearch_DeleteTitle"]) is not var (window, owner))
        {
            return Task.FromResult(false);
        }

        confirmation.Answered += (_, delete) => window.Close(delete);
        return window.ShowDialog<bool>(owner);
    }

    private static (Window Window, Window Owner)? Create(object content, string title)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return null;
        }

        var window = new Window
        {
            Title = title,
            Content = content,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        return (window, owner);
    }
}
