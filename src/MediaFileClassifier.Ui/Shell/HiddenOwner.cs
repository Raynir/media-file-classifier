using Avalonia;
using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Shell;

/// <summary>
/// Dialogs that say how long work ended: the main window can be hidden in the system tray by then (E05-S07), and
/// Avalonia refuses a hidden owner.
/// </summary>
internal static class HiddenOwner
{
    /// <summary>
    /// Shows a dialog, at once or when the hidden owner is back.
    /// </summary>
    /// <typeparam name="TResult">The dialog's result.</typeparam>
    /// <param name="dialog">The dialog.</param>
    /// <param name="owner">The main window.</param>
    /// <returns>The result; the default when the owner closed without coming back.</returns>
    public static async Task<TResult?> ShowDialogOnceVisibleAsync<TResult>(this Window dialog, Window owner)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ArgumentNullException.ThrowIfNull(owner);

        return await IsVisibleAgainAsync(owner).ConfigureAwait(true) ? await dialog.ShowDialog<TResult>(owner).ConfigureAwait(true) : default;
    }

    private static async Task<bool> IsVisibleAgainAsync(Window owner)
    {
        if (owner.IsVisible)
        {
            return true;
        }

        var outcome = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClosed(object? sender, EventArgs e) => outcome.TrySetResult(false);
        void OnChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty && owner.IsVisible)
            {
                outcome.TrySetResult(true);
            }
        }

        owner.Closed += OnClosed;
        owner.PropertyChanged += OnChanged;
        try
        {
            // It can hide again before this goes on.
            return await outcome.Task.ConfigureAwait(true) && (owner.IsVisible || await IsVisibleAgainAsync(owner).ConfigureAwait(true));
        }
        finally
        {
            owner.Closed -= OnClosed;
            owner.PropertyChanged -= OnChanged;
        }
    }
}
