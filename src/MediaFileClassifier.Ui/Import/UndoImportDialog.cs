using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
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
/// The Undo dialog as a window over the one in front.
/// </summary>
/// <param name="create">Makes the dialog's view model.</param>
/// <param name="localizer">UI strings.</param>
public sealed class UndoImportDialog(Func<UndoImportViewModel> create, Localizer localizer) : IUndoImportDialog
{
    private bool shown;

    /// <inheritdoc />
    public async Task ShowAsync()
    {
        if (shown || Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } main } desktop)
        {
            return;
        }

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

        shown = true;
        try
        {
            var reading = viewModel.InitializeAsync();
            await dialog.ShowDialog(desktop.Windows.FirstOrDefault(window => window.IsActive) ?? main);
            await reading;
        }
        finally
        {
            shown = false;
        }
    }
}
