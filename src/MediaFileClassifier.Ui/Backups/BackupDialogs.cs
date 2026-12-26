using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Backups;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// Shows the backup and restore windows as modal windows over the main window.
/// </summary>
/// <param name="backUp">Makes the Back up window's view model.</param>
/// <param name="restore">Makes the Restore window's view model.</param>
/// <param name="localizer">UI strings.</param>
public sealed class BackupDialogs(Func<BackUpLibraryViewModel> backUp, Func<RestoreLibraryViewModel> restore, Localizer localizer) : IBackupDialogs
{
    private Window? backUpWindow;

    /// <inheritdoc />
    public async Task ShowBackUpAsync()
    {
        if (backUpWindow is not null)
        {
            backUpWindow.Activate();
            return;
        }

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } main })
        {
            return;
        }

        var viewModel = backUp();
        var dialog = CreateWindow(localizer["Backup_Title"], viewModel);
        viewModel.CloseRequested += (_, _) => dialog.Close();
        backUpWindow = dialog;

        // Over a dialog that is open already, such as Settings.
        var owner = main.OwnedWindows.LastOrDefault() ?? main;
        try
        {
            await viewModel.InitializeAsync();
            await dialog.ShowDialog(owner);
        }
        finally
        {
            backUpWindow = null;
            viewModel.WindowClosed();
        }
    }

    /// <inheritdoc />
    public Task ShowRestoreAsync() => ShowAsync(viewModel => viewModel.InitializeAsync());

    /// <inheritdoc />
    public Task ShowUndoRestoreAsync(string restoreId) => ShowAsync(viewModel =>
    {
        viewModel.InitializeUndo(restoreId);
        return Task.CompletedTask;
    });

    private async Task ShowAsync(Func<RestoreLibraryViewModel, Task> initialize)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } main })
        {
            return;
        }

        var viewModel = restore();
        viewModel.BackUp = ShowBackUpAsync;
        viewModel.Undo = ShowUndoRestoreAsync;
        var dialog = CreateWindow(localizer["Restore_Title"], viewModel);
        viewModel.CloseRequested += (_, _) => dialog.Close();

        // Not while the data is being replaced.
        dialog.Closing += (_, e) => e.Cancel = viewModel.IsRunning;
        var owner = main.OwnedWindows.LastOrDefault() ?? main;
        try
        {
            var initialized = initialize(viewModel);
            var shown = dialog.ShowDialog(owner);
            await initialized;
            await shown;
        }
        finally
        {
            viewModel.WindowClosed();
        }
    }

    private static Window CreateWindow(string title, object content) => new()
    {
        Title = title,
        Content = content,
        SizeToContent = SizeToContent.WidthAndHeight,
        CanResize = false,
        ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };
}
