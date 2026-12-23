using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Import;

namespace MediaFileClassifier.Ui.Import;

/// <summary>
/// Shows the import dialog (E07-S09).
/// </summary>
public interface IImportMetadataDialog
{
    /// <summary>
    /// Opens the dialog and waits until it closes. Closing it doesn't cancel a running import.
    /// </summary>
    /// <param name="packagePath">The package to check, or <see langword="null"/> to show how the last import ended.</param>
    /// <returns>A task that completes when the dialog closes.</returns>
    Task ShowAsync(string? packagePath);
}

/// <summary>
/// Shows the import dialog in a modal window over the main window.
/// </summary>
/// <param name="create">Makes the dialog's view model.</param>
/// <param name="localizer">UI strings.</param>
public sealed class ImportMetadataDialog(Func<ImportMetadataViewModel> create, Localizer localizer) : IImportMetadataDialog
{
    /// <inheritdoc />
    public async Task ShowAsync(string? packagePath)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } main })
        {
            return;
        }

        var viewModel = create();
        var dialog = new Window
        {
            Title = localizer["Import_Title"],
            Content = viewModel,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        viewModel.CloseRequested += (_, _) => dialog.Close();
        dialog.Closed += (_, _) => viewModel.WindowClosed();

        var owner = main.OwnedWindows.LastOrDefault() ?? main;
        try
        {
            // The check runs while the dialog shows its first step.
            var checking = viewModel.InitializeAsync(packagePath);
            await dialog.ShowDialog(owner);
            await checking;
        }
        catch
        {
            viewModel.WindowClosed();
            throw;
        }
    }
}
