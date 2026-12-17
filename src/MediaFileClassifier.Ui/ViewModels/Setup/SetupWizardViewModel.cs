using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Setup;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// How the setup wizard was started (D843, D849).
/// </summary>
public enum SetupWizardMode
{
    /// <summary>On the first launch, or to finish an unfinished first run: every step.</summary>
    FirstRun,

    /// <summary>From Help or Settings: from Hardware, without the welcome and library steps.</summary>
    Rerun,
}

/// <summary>
/// The setup wizard (E19-S07-T01, D843, D844, D849): a step list, and Back, Skip and Next on each step, "Skip setup"
/// on every page, and the Done page's button. The first run records the step it is on, so closing the app midway
/// resumes there, and finishing or skipping it records that setup is completed.
/// </summary>
public sealed partial class SetupWizardViewModel : ViewModelBase
{
    private readonly ISettingsStore store;
    private readonly Localizer localizer;
    private readonly IReadOnlyList<WizardStepViewModel> all;
    private readonly Func<bool> hasLibrary;
    private bool finished;

    /// <summary>
    /// Initializes a new instance of the <see cref="SetupWizardViewModel"/> class.
    /// </summary>
    /// <param name="mode">How the wizard was started.</param>
    /// <param name="steps">Every step in order; those the mode leaves out are dropped.</param>
    /// <param name="store">Stores the wizard's progress.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="hasLibrary">Tells whether a library is open, for the Done page's button.</param>
    public SetupWizardViewModel(SetupWizardMode mode, IEnumerable<WizardStepViewModel> steps, ISettingsStore store, Localizer localizer, Func<bool>? hasLibrary = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        Mode = mode;
        this.store = store;
        this.localizer = localizer;
        this.hasLibrary = hasLibrary ?? (() => false);
        all = [.. steps.Where(step => mode == SetupWizardMode.FirstRun || step.Id is not (WizardStepId.Welcome or WizardStepId.Library))];
        if (all.Count == 0 || all[^1].Id != WizardStepId.Done)
        {
            throw new ArgumentException("The wizard's last step must be Done.", nameof(steps));
        }

        foreach (var step in all)
        {
            step.PropertyChanged += OnStepChanged;
        }

        Downloads = all.OfType<ModelsStepViewModel>().FirstOrDefault();
        UpdateSteps();
    }

    /// <summary>
    /// Raised once the wizard ends: finished on the Done page, or "Skip setup".
    /// </summary>
    public event EventHandler? Finished;

    /// <summary>
    /// Gets how the wizard was started.
    /// </summary>
    public SetupWizardMode Mode { get; }

    /// <summary>
    /// Gets the models step, whose downloads the footer's strip shows from any step (D846), or <see langword="null"/>.
    /// </summary>
    public ModelsStepViewModel? Downloads { get; }

    /// <summary>
    /// Gets the steps in the wizard, in order: the step list.
    /// </summary>
    public ObservableCollection<WizardStepViewModel> Steps { get; } = [];

    /// <summary>
    /// Gets the step shown now.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StepOf), nameof(CanGoBack), nameof(IsLastStep), nameof(IsNotLastStep), nameof(FinishLabel))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand), nameof(SkipCommand), nameof(NextCommand))]
    public partial WizardStepViewModel? Current { get; private set; }

    /// <summary>
    /// Gets or sets a value indicating whether a step is applying its answer, so the buttons wait.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BackCommand), nameof(SkipCommand), nameof(NextCommand), nameof(FinishWizardCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>
    /// Gets the name of the current step's region, e.g. "Step 2 of 6, Hardware"; also the narrow window's heading.
    /// </summary>
    public string StepOf => Current is null ? string.Empty : localizer.Format("Wizard_StepOf", Steps.IndexOf(Current) + 1, Steps.Count, Current.Name);

    /// <summary>
    /// Gets a value indicating whether Back is shown: not on the first step, nor on the Done page.
    /// </summary>
    public bool CanGoBack => Current is not null && Steps.IndexOf(Current) > 0 && !IsLastStep;

    /// <summary>
    /// Gets a value indicating whether the Done page is shown, where the only button is <see cref="FinishWizardCommand"/>.
    /// </summary>
    public bool IsLastStep => Current?.Id == WizardStepId.Done;

    /// <summary>
    /// Gets a value indicating whether Skip and Next are shown.
    /// </summary>
    public bool IsNotLastStep => !IsLastStep;

    /// <summary>
    /// Gets the Done page's button: "Go to my library", "Create or open a library", or on a rerun "Close".
    /// </summary>
    public string FinishLabel => localizer.Get(Mode == SetupWizardMode.Rerun ? "Wizard_Close" : hasLibrary() ? "Wizard_Done_Go" : "Wizard_Done_NoLibrary");

    /// <summary>
    /// Shows the first step, or on a first run the step it was left on (D844).
    /// </summary>
    /// <param name="resumeAt">The step to resume at, or <see langword="null"/> to start from the beginning.</param>
    /// <returns>A task that completes when the step is shown.</returns>
    public Task StartAsync(WizardStepId? resumeAt = null)
    {
        var index = resumeAt is { } id ? Math.Max(0, IndexOf(id)) : 0;
        for (var i = 0; i < index; i++)
        {
            Steps[i].State = WizardStepState.Done;
        }

        return ShowAsync(Steps[index]);
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        if (Current is not { } step)
        {
            return;
        }

        IsBusy = true;
        try
        {
            if (!await step.ApplyAsync())
            {
                return;
            }
        }
        finally
        {
            IsBusy = false;
        }

        step.State = WizardStepState.Done;
        await ShowNextAsync(step);
    }

    [RelayCommand(CanExecute = nameof(CanMove))]
    private async Task SkipAsync()
    {
        if (Current is { } step)
        {
            step.State = WizardStepState.Skipped;
            await ShowNextAsync(step);
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoBackNow))]
    private async Task BackAsync()
    {
        if (Current is { } step && Steps.IndexOf(step) is var index and > 0)
        {
            // A step left with Back keeps its earlier state (done or skipped); one never left stays pending.
            if (step.State == WizardStepState.Current)
            {
                step.State = WizardStepState.Pending;
            }

            await ShowAsync(Steps[index - 1]);
        }
    }

    // "Skip setup" ends the wizard from any page (D844).
    [RelayCommand]
    private void SkipSetup() => Finish();

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void FinishWizard() => Finish();

    private bool IsIdle() => !IsBusy;

    private bool CanMove() => !IsBusy && Current is not null && !IsLastStep;

    private bool CanGoNext() => CanMove() && Current is { CanGoNext: true };

    private bool CanGoBackNow() => !IsBusy && CanGoBack;

    private void Finish()
    {
        if (finished)
        {
            return;
        }

        finished = true;
        if (Mode == SetupWizardMode.FirstRun)
        {
            store.SetValue(SetupWizardSettings.Completed, true);
            store.SetValue(SetupWizardSettings.Step, string.Empty);
        }

        foreach (var step in all)
        {
            step.PropertyChanged -= OnStepChanged;
        }

        Finished?.Invoke(this, EventArgs.Empty);
    }

    private Task ShowNextAsync(WizardStepViewModel step)
    {
        var index = Steps.IndexOf(step);
        return index + 1 < Steps.Count ? ShowAsync(Steps[index + 1]) : Task.CompletedTask;
    }

    private async Task ShowAsync(WizardStepViewModel step)
    {
        if (Current is { State: WizardStepState.Current } previous && previous != step)
        {
            previous.State = WizardStepState.Pending;
        }

        step.State = WizardStepState.Current;
        if (step is DoneStepViewModel done)
        {
            done.Summarize(Steps);
        }

        Current = step;
        if (Mode == SetupWizardMode.FirstRun && !finished)
        {
            store.SetValue(SetupWizardSettings.Step, step.Id.ToString());
        }

        await step.EnterAsync();
    }

    private int IndexOf(WizardStepId id)
    {
        for (var i = 0; i < Steps.Count; i++)
        {
            if (Steps[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private void OnStepChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WizardStepViewModel.IsIncluded))
        {
            UpdateSteps();
            OnPropertyChanged(nameof(StepOf));
        }
        else if (e.PropertyName == nameof(WizardStepViewModel.CanGoNext) && sender == Current)
        {
            NextCommand.NotifyCanExecuteChanged();
        }
    }

    // The step list holds the included steps, e.g. the local server step once a server is found (D847).
    private void UpdateSteps()
    {
        var included = all.Where(step => step.IsIncluded || step == Current).ToList();
        if (included.SequenceEqual(Steps))
        {
            return;
        }

        Steps.Clear();
        foreach (var step in included)
        {
            Steps.Add(step);
        }
    }
}
