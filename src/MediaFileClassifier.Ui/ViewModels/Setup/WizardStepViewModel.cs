using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// The steps of the setup wizard, in order (D843).
/// </summary>
public enum WizardStepId
{
    /// <summary>Welcome and privacy (first run only).</summary>
    Welcome,

    /// <summary>Hardware and the model tier.</summary>
    Hardware,

    /// <summary>Model downloads.</summary>
    Models,

    /// <summary>A local AI server (only when one is found).</summary>
    Server,

    /// <summary>The library (first run only).</summary>
    Library,

    /// <summary>What was set up.</summary>
    Done,
}

/// <summary>
/// Where a step is in the wizard, as the step list shows it.
/// </summary>
public enum WizardStepState
{
    /// <summary>Not reached yet.</summary>
    Pending,

    /// <summary>Shown now.</summary>
    Current,

    /// <summary>Finished with Next.</summary>
    Done,

    /// <summary>Skipped.</summary>
    Skipped,
}

/// <summary>
/// One step of the setup wizard (E19-S07-T01). The wizard moves between steps; each step shows its own content and
/// applies its own answer when the user presses Next (D844: nothing is applied before).
/// </summary>
public abstract partial class WizardStepViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="WizardStepViewModel"/> class.
    /// </summary>
    /// <param name="id">The step.</param>
    /// <param name="localizer">UI strings.</param>
    protected WizardStepViewModel(WizardStepId id, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        Id = id;
        Localizer = localizer;
        Name = localizer.Get("Wizard_Step_" + id);
        IsIncluded = true;
        CanGoNext = true;
        NextLabel = localizer.Get("Wizard_Next");
    }

    /// <summary>
    /// Gets the step.
    /// </summary>
    public WizardStepId Id { get; }

    /// <summary>
    /// Gets the step's name in the step list, e.g. "Hardware".
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the step's title, e.g. "Your computer".
    /// </summary>
    public abstract string Title { get; }

    /// <summary>
    /// Gets the line under the title saying what the step is for.
    /// </summary>
    public virtual string Intro => string.Empty;

    /// <summary>
    /// Gets the step's text lines, shown until the step has controls of its own (E19-S07-T02).
    /// </summary>
    public ObservableCollection<string> Lines { get; } = [];

    /// <summary>
    /// Gets or sets where the step is in the wizard.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Caption), nameof(IsCurrent), nameof(IsDone), nameof(IsSkipped), nameof(IsPending))]
    public partial WizardStepState State { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the step is in the wizard: the local server step is only when a server
    /// is found (D847).
    /// </summary>
    [ObservableProperty]
    public partial bool IsIncluded { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether Next is enabled: e.g. the models step until a download or import started.
    /// </summary>
    [ObservableProperty]
    public partial bool CanGoNext { get; protected set; }

    /// <summary>
    /// Gets or sets the Next button's text, e.g. "Create library and start" on the library step (D848).
    /// </summary>
    [ObservableProperty]
    public partial string NextLabel { get; protected set; }

    /// <summary>
    /// Gets the step's line on the Done page once it was finished with Next, e.g. "Hardware: Compact tier", or
    /// <see langword="null"/> for the plain "set up" line (D848).
    /// </summary>
    public virtual string? Result => null;

    /// <summary>
    /// Gets the step's line on the Done page once it was skipped, e.g. "Models: skipped. You can download them from the
    /// banner or Settings.", or <see langword="null"/> for the plain "skipped" line.
    /// </summary>
    public virtual string? SkippedResult => null;

    /// <summary>
    /// Gets the caption under the step's name in the list: "Skipped" for a skipped step, so it isn't told by colour
    /// alone.
    /// </summary>
    public string Caption => State == WizardStepState.Skipped ? Localizer.Get("Wizard_Skipped") : string.Empty;

    /// <summary>Gets a value indicating whether the step is shown now.</summary>
    public bool IsCurrent => State == WizardStepState.Current;

    /// <summary>Gets a value indicating whether the step was finished with Next.</summary>
    public bool IsDone => State == WizardStepState.Done;

    /// <summary>Gets a value indicating whether the step was skipped.</summary>
    public bool IsSkipped => State == WizardStepState.Skipped;

    /// <summary>Gets a value indicating whether the step wasn't reached yet.</summary>
    public bool IsPending => State == WizardStepState.Pending;

    /// <summary>
    /// Gets UI strings.
    /// </summary>
    protected Localizer Localizer { get; }

    /// <summary>
    /// Called each time the step is shown.
    /// </summary>
    /// <returns>A task that completes when the step is ready.</returns>
    public virtual Task EnterAsync() => Task.CompletedTask;

    /// <summary>
    /// Applies the step's answer, when the user presses Next.
    /// </summary>
    /// <returns><c>true</c> to go on to the next step, <c>false</c> to stay (e.g. the answer isn't valid).</returns>
    public virtual Task<bool> ApplyAsync() => Task.FromResult(true);
}
