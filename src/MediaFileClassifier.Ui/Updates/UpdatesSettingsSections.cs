using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Abstractions.Updates;
using MediaFileClassifier.Ui.About;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Ui.Updates;

/// <summary>
/// Settings › Updates › Version (E19-S05, design 4): the running version, and in a build that can't update itself the
/// line that says so (user, 2026-12-17).
/// </summary>
/// <param name="service">The update service.</param>
/// <param name="version">The running build's version.</param>
public sealed class UpdatesVersionSectionViewModel(UpdateService service, AppVersion version) : ViewModelBase
{
    /// <summary>Gets the version with its commit, e.g. <c>1.6.0 (a1b2c3d)</c>.</summary>
    public string VersionText => version.Text;

    /// <summary>Gets a value indicating whether this build can't update itself.</summary>
    public bool IsNotInstalled => !service.CanUpdate;
}

/// <summary>
/// Settings › Updates › Update status (E19-S05, design 4, D840): under the switch and the channel, the notices that
/// follow them ("Automatic checks are off.", the Beta warning, "You stay on 1.7.0-beta.2 until Stable passes it."),
/// Check now and the last check's time. The switch and the channel themselves are ordinary settings (D850).
/// </summary>
public sealed partial class UpdatesStatusSectionViewModel : ViewModelBase, IOptionalSection
{
    private readonly UpdateService service;
    private readonly UpdateViewModel card;
    private readonly ISettingsStore settings;
    private readonly Localizer localizer;

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdatesStatusSectionViewModel"/> class.
    /// </summary>
    /// <param name="service">The update service.</param>
    /// <param name="card">The update card, which Check now opens.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="post">Runs an action on the UI thread; tests run it at once.</param>
    public UpdatesStatusSectionViewModel(UpdateService service, UpdateViewModel card, ISettingsStore settings, Localizer localizer, Action<Action>? post = null)
    {
        this.service = service;
        this.card = card;
        this.settings = settings;
        this.localizer = localizer;
        var run = post ?? (action => UiDispatch.Post(action));
        service.Changed += (_, _) => run(Refresh);
        settings.Changed += (_, e) =>
        {
            if (e.Setting == UpdateSettings.CheckAutomatically || e.Setting == UpdateSettings.Channel)
            {
                run(Refresh);
            }
        };
    }

    /// <summary>
    /// Gets a value indicating whether there is anything to show: a build that can't update often has nothing.
    /// </summary>
    public bool HasContent => CanCheck || ShowsChecksOff || ShowsBetaWarning || ShowsAhead;

    /// <summary>Gets a value indicating whether this build can check for updates.</summary>
    public bool CanCheck => service.CanUpdate;

    /// <summary>Gets a value indicating whether "Automatic checks are off." shows.</summary>
    public bool ShowsChecksOff => service.CanUpdate && !settings.Get(UpdateSettings.CheckAutomatically);

    /// <summary>Gets a value indicating whether the Beta warning shows.</summary>
    public bool ShowsBetaWarning => settings.Get(UpdateSettings.Channel) == UpdateChannel.Beta;

    /// <summary>Gets a value indicating whether the "you stay on this beta" note shows.</summary>
    public bool ShowsAhead => settings.Get(UpdateSettings.Channel) == UpdateChannel.Stable && service.IsCurrentPrerelease;

    /// <summary>Gets the "you stay on this beta" note.</summary>
    public string AheadText => localizer.Format("Setting_UpdateChannel_Ahead", service.CurrentVersion);

    /// <summary>Gets the last check's time.</summary>
    public string LastCheckedText => service.LastCheckedAt is { } at
        ? localizer.Format("Setting_UpdateLastChecked", Format.DateTime(at.ToLocalTime()))
        : localizer.Get("Setting_UpdateNeverChecked");

    [RelayCommand]
    private Task CheckNowAsync() => card.CheckAsync();

    private void Refresh()
    {
        OnPropertyChanged(nameof(HasContent));
        OnPropertyChanged(nameof(ShowsChecksOff));
        OnPropertyChanged(nameof(ShowsBetaWarning));
        OnPropertyChanged(nameof(ShowsAhead));
        OnPropertyChanged(nameof(AheadText));
        OnPropertyChanged(nameof(LastCheckedText));
    }
}
