using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Collections;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// Shows the collection dialogs (E11-S02-T02), so tests can answer them without a window.
/// </summary>
public interface ICollectionDialogs
{
    /// <summary>
    /// Shows the New collection or Rename dialog.
    /// </summary>
    /// <param name="name">The dialog's view-model.</param>
    /// <returns><see langword="true"/> when the name was saved.</returns>
    Task<bool> ShowNameAsync(CollectionNameViewModel name);

    /// <summary>
    /// Asks whether to delete a collection.
    /// </summary>
    /// <param name="confirmation">The dialog's view-model.</param>
    /// <returns><see langword="true"/> to delete it.</returns>
    Task<bool> ConfirmDeleteAsync(DeleteCollectionViewModel confirmation);

    /// <summary>
    /// Shows the "More collections…" picker.
    /// </summary>
    /// <param name="picker">The dialog's view-model.</param>
    /// <returns><see langword="true"/> when the user pressed OK.</returns>
    Task<bool> ShowPickerAsync(CollectionPickerViewModel picker);

    /// <summary>
    /// Shows the "Move to…" picker (E11-S04).
    /// </summary>
    /// <param name="move">The dialog's view-model.</param>
    /// <returns><see langword="true"/> when the user pressed Move.</returns>
    Task<bool> ShowMoveAsync(MoveCollectionViewModel move);
}

/// <summary>
/// Shows the collection dialogs as modal windows over the main window.
/// </summary>
/// <param name="localizer">UI strings.</param>
public sealed class CollectionDialogs(Localizer localizer) : ICollectionDialogs
{
    /// <inheritdoc />
    public Task<bool> ShowNameAsync(CollectionNameViewModel name)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (Create(name, name.Title) is not var (window, owner))
        {
            return Task.FromResult(false);
        }

        name.Answered += (_, saved) => window.Close(saved);
        return window.ShowDialog<bool>(owner);
    }

    /// <inheritdoc />
    public Task<bool> ConfirmDeleteAsync(DeleteCollectionViewModel confirmation)
    {
        ArgumentNullException.ThrowIfNull(confirmation);

        if (Create(confirmation, localizer["CollectionDelete_Title"]) is not var (window, owner))
        {
            return Task.FromResult(false);
        }

        confirmation.Answered += (_, delete) => window.Close(delete);
        return window.ShowDialog<bool>(owner);
    }

    /// <inheritdoc />
    public Task<bool> ShowPickerAsync(CollectionPickerViewModel picker)
    {
        ArgumentNullException.ThrowIfNull(picker);

        if (Create(picker, picker.Title) is not var (window, owner))
        {
            return Task.FromResult(false);
        }

        picker.Answered += (_, ok) => window.Close(ok);
        return window.ShowDialog<bool>(owner);
    }

    /// <inheritdoc />
    public Task<bool> ShowMoveAsync(MoveCollectionViewModel move)
    {
        ArgumentNullException.ThrowIfNull(move);

        if (Create(move, move.Title) is not var (window, owner))
        {
            return Task.FromResult(false);
        }

        move.Answered += (_, ok) => window.Close(ok);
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
