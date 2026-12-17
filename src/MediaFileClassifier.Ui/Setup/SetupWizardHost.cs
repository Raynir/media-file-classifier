using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Setup;
using MediaFileClassifier.UseCases.Updates;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Setup;

/// <summary>
/// Shows the setup wizard in the main content area (E19-S07-T01, D843): on the first launch in place of the welcome
/// screen, and on a rerun from Help or Settings in place of the page shown (D849). The library shell puts the page back
/// when the wizard ends.
/// </summary>
public sealed class SetupWizardHost
{
    private readonly ShellRegions regions;
    private readonly ISettingsStore store;
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly ILibrarySession? session;
    private readonly ILogger<HardwareStepViewModel>? logger;
    private readonly UpdateService? updates;

    /// <summary>
    /// Initializes a new instance of the <see cref="SetupWizardHost"/> class.
    /// </summary>
    /// <param name="regions">The main window areas.</param>
    /// <param name="store">Holds the wizard's progress.</param>
    /// <param name="sender">Sends the steps' queries and commands.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="session">Holds the open library, or <see langword="null"/> for none.</param>
    /// <param name="logger">Logger for the steps.</param>
    /// <param name="updates">The update service, which tells whether this build can update itself (D874).</param>
    public SetupWizardHost(ShellRegions regions, ISettingsStore store, ISender sender, Localizer localizer, ILibrarySession? session = null, ILogger<HardwareStepViewModel>? logger = null, UpdateService? updates = null)
    {
        this.updates = updates;
        this.regions = regions;
        this.store = store;
        this.sender = sender;
        this.localizer = localizer;
        this.session = session;
        this.logger = logger;
    }

    /// <summary>
    /// Raised after the wizard ended, so the page it replaced can come back.
    /// </summary>
    public event EventHandler? Closed;

    /// <summary>
    /// Gets the wizard while it's shown, or <see langword="null"/>.
    /// </summary>
    public SetupWizardViewModel? Current { get; private set; }

    /// <summary>
    /// Gets the page the wizard replaced, or <see langword="null"/>.
    /// </summary>
    public ViewModelBase? Replaced { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the first-run wizard was finished, skipped or dismissed.
    /// </summary>
    public bool IsCompleted => store.Get(SetupWizardSettings.Completed);

    /// <summary>
    /// Gets a value indicating whether a first run was started and left midway, so the welcome screen offers to finish
    /// it (D844).
    /// </summary>
    public bool HasUnfinishedRun => !IsCompleted && !string.IsNullOrEmpty(store.Get(SetupWizardSettings.Step));

    /// <summary>
    /// Gets whether the wizard shows on its own: setup isn't completed and there's no recent library (D843).
    /// </summary>
    /// <param name="recentLibraries">The number of recent libraries.</param>
    /// <returns><c>true</c> to show it.</returns>
    public bool ShouldShowOnLaunch(int recentLibraries) => Current is null && !IsCompleted && recentLibraries == 0;

    /// <summary>
    /// Shows the wizard, unless it's shown already. A first run resumes at the step it was left on.
    /// </summary>
    /// <param name="mode">How it's started.</param>
    public void Open(SetupWizardMode mode)
    {
        if (Current is not null)
        {
            regions.Browser = Current;
            return;
        }

        WizardStepId? resumeAt = mode == SetupWizardMode.FirstRun && Enum.TryParse<WizardStepId>(store.Get(SetupWizardSettings.Step), out var step) ? step : null;
        Replaced = regions.Browser;
        Current = new SetupWizardViewModel(mode, CreateSteps(), store, localizer, () => session?.Current is not null);
        Current.Finished += OnFinished;
        regions.Browser = Current;
        _ = Current.StartAsync(resumeAt);
    }

    /// <summary>
    /// Records that the user doesn't want to finish setting up ("Dismiss" on the welcome screen's banner).
    /// </summary>
    public void Dismiss()
    {
        store.SetValue(SetupWizardSettings.Completed, true);
        store.SetValue(SetupWizardSettings.Step, string.Empty);
    }

    private IEnumerable<WizardStepViewModel> CreateSteps() =>
    [
        new WelcomeStepViewModel(localizer, store, updates?.CanUpdate ?? false),
        new HardwareStepViewModel(localizer, sender, logger),
        new WizardStepShellViewModel(WizardStepId.Models, localizer, "Wizard_Models_Title", "Wizard_Models_Intro"),

        // Shown only once a local server is found (D847), which E19-S07-T02 (MFC-898) detects.
        new WizardStepShellViewModel(WizardStepId.Server, localizer, "Wizard_Step_Server", "Wizard_Server_Intro") { IsIncluded = false },
        new WizardStepShellViewModel(WizardStepId.Library, localizer, "Wizard_Library_Title", "Wizard_Library_Intro"),
        new DoneStepViewModel(localizer),
    ];

    private void OnFinished(object? sender, EventArgs e)
    {
        if (Current is { } wizard)
        {
            wizard.Finished -= OnFinished;
        }

        Current = null;
        Closed?.Invoke(this, EventArgs.Empty);
        Replaced = null;
    }
}
