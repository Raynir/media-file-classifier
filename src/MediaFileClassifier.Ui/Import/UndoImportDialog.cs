using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Import;

namespace MediaFileClassifier.Ui.Import;

/// <summary>
/// Asks before the last metadata import is undone, and undoes it.
/// </summary>
public interface IUndoImportDialog
{
    /// <summary>
    /// Shows the dialog for the open library's report.
    /// </summary>
    /// <returns>A task that completes when the dialog closes.</returns>
    Task ShowAsync();
}

/// <summary>
/// The Undo dialog as a window over the main one.
/// </summary>
/// <param name="create">Makes the dialog's view model.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="guard">Asks about staged edits first: undo closes the library.</param>
public sealed class UndoImportDialog(Func<UndoImportViewModel> create, Localizer localizer, UnsavedChangesGuard? guard = null) : IUndoImportDialog
{
    private bool shown;

    /// <inheritdoc />
    public async Task ShowAsync()
    {
        if (shown)
        {
            return;
        }

        shown = true;
        try
        {
            // Before the changes are counted, so edits saved here are in the counts.
            if ((guard is null || await guard.ConfirmLeaveAsync())
                && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } main })
            {
                await ShowOverAsync(main);
            }
        }
        finally
        {
            shown = false;
        }
    }

    private async Task ShowOverAsync(Window main)
    {
        var viewModel = create();
        var dialog = new Window
        {
            Title = localizer["Undo_Title"],
            Content = viewModel,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        viewModel.CloseRequested += (_, _) => dialog.Close();

        // Closing it half-way would leave a closed library with nothing to say why.
        dialog.Closing += (_, e) => e.Cancel = viewModel.IsRestoring;

        // Over the main window even when the activity log asked: the main one must not open another library meanwhile.
        var reading = viewModel.InitializeAsync();
        await dialog.ShowDialog(main);
        await reading;
    }
}
