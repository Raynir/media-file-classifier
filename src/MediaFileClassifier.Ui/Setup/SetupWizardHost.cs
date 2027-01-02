using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Models;
using MediaFileClassifier.Ui.ViewModels.Setup;
using MediaFileClassifier.UseCases.Updates;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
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
    private readonly IServiceProvider? services;
    private IReadOnlyList<WizardStepViewModel> steps = [];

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
    /// <param name="services">
    /// Gives the steps the model banner, folder pickers, library locations and search bar (E19-S07-T02), or
    /// <see langword="null"/> for a wizard without the models and library steps' controls (tests).
    /// </param>
    public SetupWizardHost(ShellRegions regions, ISettingsStore store, ISender sender, Localizer localizer, ILibrarySession? session = null, ILogger<HardwareStepViewModel>? logger = null, UpdateService? updates = null, IServiceProvider? services = null)
    {
        this.updates = updates;
        this.services = services;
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
        steps = CreateSteps();
        Current = new SetupWizardViewModel(mode, steps, store, localizer, () => session?.Current is not null);
        Current.Finished += OnFinished;
        // The step is picked before the view shows, which binds to it (MFC-1262).
        _ = Current.StartAsync(resumeAt);
        regions.Browser = Current;

        // Detection starts at once and never blocks a step: the hardware is usually known before its step shows, and
        // the local server step joins the list when a server answers (D845, D847).
        foreach (var wizardStep in steps)
        {
            (wizardStep as HardwareStepViewModel)?.Detect();
            (wizardStep as ServerStepViewModel)?.Detect();
        }
    }

    /// <summary>
    /// Records that the user doesn't want to finish setting up ("Dismiss" on the welcome screen's banner).
    /// </summary>
    public void Dismiss()
    {
        store.SetValue(SetupWizardSettings.Completed, true);
        store.SetValue(SetupWizardSettings.Step, string.Empty);
    }

    private List<WizardStepViewModel> CreateSteps()
    {
        var banner = services?.GetService<ModelBannerViewModel>();
        var platform = services?.GetService<IPlatformServices>();
        var locations = services?.GetService<ILibraryLocations>();
        var server = new ServerStepViewModel(localizer, sender, logger);
        return
        [
            new WelcomeStepViewModel(localizer, store, updates?.CanUpdate ?? false),
            new HardwareStepViewModel(localizer, sender, logger),
            banner is null
                ? new WizardStepShellViewModel(WizardStepId.Models, localizer, "Wizard_Models_Title", "Wizard_Models_Intro")
                : new ModelsStepViewModel(localizer, sender, banner, services?.GetService<TimeProvider>(), logger),
            server,
            platform is null || locations is null
                ? new WizardStepShellViewModel(WizardStepId.Library, localizer, "Wizard_Library_Title", "Wizard_Library_Intro")
                : new LibraryStepViewModel(localizer, sender, platform, locations, logger),
            new DoneStepViewModel(localizer, server, services?.GetService<ICapabilityService>(), services?.GetService<IAppPaths>(), services?.GetService<IFolderLauncher>()),
        ];
    }

    private void OnFinished(object? sender, EventArgs e)
    {
        if (Current is { } wizard)
        {
            wizard.Finished -= OnFinished;
        }

        var mode = Current?.Mode;
        Current = null;
        foreach (var step in steps.OfType<IDisposable>())
        {
            step.Dispose();
        }

        steps = [];
        Closed?.Invoke(this, EventArgs.Empty);
        Replaced = null;

        // "Go to my library" opens the media with the search box focused (D848).
        if (mode == SetupWizardMode.FirstRun && session?.Current is not null && services?.GetService<SearchBarViewModel>() is { } search)
        {
            Dispatcher.UIThread.Post(search.RequestFocus, DispatcherPriority.Background);
        }
    }
}
