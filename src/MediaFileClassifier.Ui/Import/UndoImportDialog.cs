using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;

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
/// <param name="work">Says whether the undo has registered for quitting to wait, or <see langword="null"/> for none.</param>
public sealed class UndoImportDialog(Func<UndoImportViewModel> create, Localizer localizer, UnsavedChangesGuard? guard = null, LibraryWorkRegistry? work = null) : IUndoImportDialog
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

    /// <summary>
    /// Shows the window over another one.
    /// </summary>
    /// <param name="main">The window it belongs to.</param>
    /// <returns>A task that completes when it has closed.</returns>
    public async Task ShowOverAsync(Window main)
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

        // Closing it half-way would leave a closed library with nothing to say why. When the whole app closes, the main
        // window has to be asked instead: the quit guard waits for the undo and says so (MFC-1214).
        // Until the undo has registered, the guard can't see it, so the window stays then. Once it has, the app may close
        // also when the undo has already ended and the view model hasn't said so yet, and once quitting has begun, when an
        // undo can't start anymore (MFC-1241).
        var undosBefore = work?.ReopeningUndosBegun;
        dialog.Closing += (_, e) => e.Cancel = viewModel.IsRestoring
            && ((work?.IsQuitting != true && work?.ReopeningUndosBegun == undosBefore) || e.CloseReason is not
                (WindowCloseReason.OwnerWindowClosing or WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown));

        // Over the main window even when the activity log asked: the main one must not open another library meanwhile.
        var reading = viewModel.InitializeAsync();
        await dialog.ShowDialog(main);
        await reading;
    }
}
