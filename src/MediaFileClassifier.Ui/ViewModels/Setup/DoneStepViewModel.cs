using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// The last step (D848): one line per earlier step, saying whether it was set up or skipped. E19-S07-T02 (MFC-898)
/// adds each step's own result, e.g. the download progress.
/// </summary>
/// <param name="localizer">UI strings.</param>
public sealed class DoneStepViewModel(Localizer localizer) : WizardStepViewModel(WizardStepId.Done, localizer)
{
    /// <inheritdoc />
    public override string Title => Localizer.Get("Wizard_Done_Title");

    /// <summary>
    /// Lists what the earlier steps did.
    /// </summary>
    /// <param name="steps">The wizard's steps, this one included.</param>
    public void Summarize(IEnumerable<WizardStepViewModel> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        Lines.Clear();
        foreach (var step in steps.Where(step => step.Id is not (WizardStepId.Welcome or WizardStepId.Done)))
        {
            Lines.Add(Localizer.Format(step.IsSkipped ? "Wizard_Done_StepSkipped" : "Wizard_Done_StepDone", step.Name));
        }
    }
}
