using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.Ui.Views.Settings;

namespace MediaFileClassifier.Ui.Settings;

/// <summary>
/// Opens the settings window on the desktop, owned by the main window. Only one is open at a time.
/// </summary>
/// <param name="viewModel">The settings view model.</param>
public sealed class SettingsWindowPresenter(SettingsViewModel viewModel)
{
    private SettingsWindow? window;

    /// <summary>
    /// Gets a value indicating whether the app has windows, so the settings window can be shown.
    /// </summary>
    public static bool IsSupported => Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime;

    /// <summary>
    /// Shows the settings window, or brings it to the front if it's already open.
    /// </summary>
    public void Show() => Show(null);

    /// <summary>
    /// Shows the settings window on a category, or brings it to the front if it's already open.
    /// </summary>
    /// <param name="category">The category to open on, or <see langword="null"/> to keep the current one.</param>
    public void Show(string? category)
    {
        if (category is not null)
        {
            viewModel.SelectCategory(category);
        }

        if (window is not null)
        {
            window.Activate();
            return;
        }

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return;
        }

        window = new SettingsWindow { DataContext = viewModel };
        window.Closed += (_, _) => window = null;
        window.Show(owner);
    }

    /// <summary>
    /// Closes the settings window if it's open, e.g. before the setup wizard reruns in the main window (E19-S07).
    /// </summary>
    public void Close() => window?.Close();
}
