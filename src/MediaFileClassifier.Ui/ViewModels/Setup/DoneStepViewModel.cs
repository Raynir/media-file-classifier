using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// The last step (D848): one line per earlier step with its result, e.g. the download progress, or that it was
/// skipped.
/// </summary>
/// <param name="localizer">UI strings.</param>
/// <param name="server">The local server step, to say when no server was found, or <see langword="null"/>.</param>
public sealed class DoneStepViewModel(Localizer localizer, WizardStepViewModel? server = null) : WizardStepViewModel(WizardStepId.Done, localizer)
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
            Lines.Add(step.IsSkipped ? step.SkippedResult ?? Localizer.Format("Wizard_Done_StepSkipped", step.Name) : step.Result ?? Localizer.Format("Wizard_Done_StepDone", step.Name));
        }

        // The local server step exists only when a server was found (D847); without it, the page says so.
        if (server is { IsIncluded: false })
        {
            Lines.Add(Localizer.Get("Wizard_Server_None"));
        }
    }
}
