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
/// <param name="restoreAsNew">Makes the Restore as a new library window's view model.</param>
/// <param name="localizer">UI strings.</param>
public sealed class BackupDialogs(
    Func<BackUpLibraryViewModel> backUp,
    Func<RestoreLibraryViewModel> restore,
    Func<RestoreAsNewLibraryViewModel> restoreAsNew,
    Localizer localizer) : INestedBackupDialogs
{
    private IBackupDialogs? outer;
    private Window? backUpWindow;
    private bool restoringAsNew;

    /// <inheritdoc />
    public IBackupDialogs Outer
    {
        get => outer ?? this;
        set => outer = value;
    }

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
        // The window shows at once: the sizes can take long on a large library.
        Task initialized;
        try
        {
            initialized = viewModel.InitializeAsync();
            await dialog.ShowDialog(owner);
        }
        finally
        {
            backUpWindow = null;
            viewModel.WindowClosed();
        }

        await initialized;
    }

    /// <inheritdoc />
    public Task ShowRestoreAsync() => ShowAsync(viewModel => viewModel.InitializeAsync());

    /// <inheritdoc />
    public Task ShowUndoRestoreAsync(string restoreId) => ShowAsync(viewModel =>
    {
        viewModel.InitializeUndo(restoreId);
        return Task.CompletedTask;
    });

    /// <inheritdoc />
    public async Task ShowRestoreAsNewAsync(string? backupPath)
    {
        if (restoringAsNew || Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } main })
        {
            return;
        }

        restoringAsNew = true;
        try
        {
            var viewModel = restoreAsNew();
            if ((backupPath ?? await viewModel.PickBackupAsync()) is not { } path)
            {
                return;
            }

            var dialog = CreateWindow(localizer["RestoreNew_Title"], viewModel);
            viewModel.CloseRequested += (_, _) => dialog.Close();

            var owner = main.OwnedWindows.LastOrDefault() ?? main;
            using var held = HoldWhileRunning(dialog, owner, main, () => viewModel.IsRunning);
            try
            {
                var initialized = viewModel.InitializeAsync(path);
                var shown = dialog.ShowDialog(owner);
                await initialized;
                await shown;
            }
            finally
            {
                viewModel.WindowClosed();
            }
        }
        finally
        {
            restoringAsNew = false;
        }
    }

    private async Task ShowAsync(Func<RestoreLibraryViewModel, Task> initialize)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } main })
        {
            return;
        }

        var viewModel = restore();
        viewModel.BackUp = ShowBackUpAsync;
        // Through the wrapper: this window closes first, and automatic backups must keep waiting.
        viewModel.RestoreAsNew = path => Outer.ShowRestoreAsNewAsync(path);
        viewModel.Undo = ShowUndoRestoreAsync;
        var dialog = CreateWindow(localizer["Restore_Title"], viewModel);
        viewModel.CloseRequested += (_, _) => dialog.Close();

        var owner = main.OwnedWindows.LastOrDefault() ?? main;
        using var held = HoldWhileRunning(dialog, owner, main, () => viewModel.IsRunning);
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

    // Keeps the dialog, and a dialog under it such as Settings, from closing while the data is being replaced. A closing
    // that comes from the main window is let through to it, so that the quit guard can hold the app until the restore ends:
    // a child that refuses would keep the guard from being asked at all.
    internal static IDisposable HoldWhileRunning(Window dialog, Window owner, Window main, Func<bool> isRunning)
    {
        List<Window> held = [dialog];
        for (var window = owner; window is not null && window != main; window = window.Owner as Window)
        {
            held.Add(window);
        }

        void Hold(object? sender, WindowClosingEventArgs e) =>
            e.Cancel |= isRunning() && e.CloseReason != WindowCloseReason.OwnerWindowClosing;

        foreach (var window in held)
        {
            window.Closing += Hold;
        }

        return new Release(() => held.ForEach(window => window.Closing -= Hold));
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

    private sealed class Release(Action release) : IDisposable
    {
        public void Dispose() => release();
    }
}
