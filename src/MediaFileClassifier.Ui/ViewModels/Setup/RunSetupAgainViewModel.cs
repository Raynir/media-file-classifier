using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.Ui.Setup;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// The "Run setup again" section of Settings › AI &amp; Models (D849): closes the settings and reruns the setup wizard
/// in the main window.
/// </summary>
/// <param name="host">Shows the wizard.</param>
/// <param name="settingsWindow">Closes the settings window, or <see langword="null"/> where there's none.</param>
public sealed partial class RunSetupAgainViewModel(SetupWizardHost host, SettingsWindowPresenter? settingsWindow = null) : ViewModelBase
{
    [RelayCommand]
    private void RunSetupAgain()
    {
        settingsWindow?.Close();
        host.Open(SetupWizardMode.Rerun);
    }
}
