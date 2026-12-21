using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Export;

namespace MediaFileClassifier.Ui.Export;

/// <summary>
/// Shows the export dialog (E07-S08-T02).
/// </summary>
public interface IExportMetadataDialog
{
    /// <summary>
    /// Opens the dialog and waits until it closes. Closing it doesn't cancel a running export.
    /// </summary>
    /// <param name="preset">The scope and its folders or items.</param>
    /// <returns>A task that completes when the dialog closes.</returns>
    Task ShowAsync(ExportPreset preset);
}

/// <summary>
/// Shows the export dialog in a modal window over the main window.
/// </summary>
/// <param name="create">Makes the dialog's view model.</param>
/// <param name="localizer">UI strings.</param>
public sealed class ExportMetadataDialog(Func<ExportMetadataViewModel> create, Localizer localizer) : IExportMetadataDialog
{
    /// <inheritdoc />
    public async Task ShowAsync(ExportPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } main })
        {
            return;
        }

        var viewModel = create();
        var dialog = new Window
        {
            Title = localizer["Export_Title"],
            Content = viewModel,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        viewModel.CloseRequested += (_, _) => dialog.Close();
        dialog.Closed += (_, _) => viewModel.WindowClosed();

        // Over a dialog that is open already, such as Manage folders, which has its Export… button.
        var owner = main.OwnedWindows.LastOrDefault() ?? main;
        try
        {
            await viewModel.InitializeAsync(preset);
            await dialog.ShowDialog(owner);
        }
        catch
        {
            // The window never opened, or failed while open: without this the model stays subscribed and the runner
            // thinks a dialog is open, which would hide every export toast.
            viewModel.WindowClosed();
            throw;
        }
    }
}
