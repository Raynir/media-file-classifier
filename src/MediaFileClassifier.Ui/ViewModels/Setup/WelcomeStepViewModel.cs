using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// The welcome and privacy step (D850): what stays on the computer, and the "Check for updates automatically" switch,
/// which is the same setting as Settings › Updates (S05). It is applied with Next, like every step's answer (D844). In a
/// build that can't update itself (D874) the switch is off and disabled, under the line Settings › Updates shows.
/// </summary>
public sealed partial class WelcomeStepViewModel : WizardStepViewModel
{
    private readonly ISettingsStore store;

    /// <summary>
    /// Initializes a new instance of the <see cref="WelcomeStepViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="store">The settings.</param>
    /// <param name="canUpdate">Whether this build can update itself.</param>
    public WelcomeStepViewModel(Localizer localizer, ISettingsStore store, bool canUpdate)
        : base(WizardStepId.Welcome, localizer)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.store = store;
        CanUpdate = canUpdate;
        CheckForUpdates = canUpdate && store.Get(UpdateSettings.CheckAutomatically);
        foreach (var key in new[] { "Wizard_Privacy_Local", "Wizard_Privacy_NoTelemetry", "Wizard_Privacy_Network" })
        {
            Lines.Add(localizer.Get(key));
        }
    }

    /// <inheritdoc />
    public override string Title => Localizer.Get("Wizard_Welcome_Title");

    /// <inheritdoc />
    public override string Intro => Localizer.Get("Wizard_Welcome_Intro");

    /// <summary>
    /// Gets a value indicating whether this build can update itself.
    /// </summary>
    public bool CanUpdate { get; }

    /// <summary>
    /// Gets a value indicating whether the switch is disabled and says why.
    /// </summary>
    public bool IsNotInstalled => !CanUpdate;

    /// <summary>
    /// Gets the switch's label.
    /// </summary>
    public string UpdateLabel => Localizer.Get("Setting_UpdateCheck");

    /// <summary>
    /// Gets the line saying updates need the installed app.
    /// </summary>
    public string NotInstalledText => Localizer.Get("Updates_NotInstalled");

    /// <summary>
    /// Gets or sets a value indicating whether the app checks for updates automatically.
    /// </summary>
    [ObservableProperty]
    public partial bool CheckForUpdates { get; set; }

    /// <inheritdoc />
    public override Task<bool> ApplyAsync()
    {
        if (CanUpdate)
        {
            store.SetValue(UpdateSettings.CheckAutomatically, CheckForUpdates);
        }

        return Task.FromResult(true);
    }
}
