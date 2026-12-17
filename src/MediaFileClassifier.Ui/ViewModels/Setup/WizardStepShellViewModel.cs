using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// A step that shows its title, intro and text lines only: the welcome and privacy step (D850), and the models, local
/// server and library steps until E19-S07-T02 (MFC-898) gives them their controls.
/// </summary>
public sealed class WizardStepShellViewModel : WizardStepViewModel
{
    private readonly string titleKey;
    private readonly string? introKey;

    /// <summary>
    /// Initializes a new instance of the <see cref="WizardStepShellViewModel"/> class.
    /// </summary>
    /// <param name="id">The step.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="titleKey">The title's resource key.</param>
    /// <param name="introKey">The intro's resource key, or <see langword="null"/> for none.</param>
    /// <param name="lineKeys">The resource keys of the text lines.</param>
    public WizardStepShellViewModel(WizardStepId id, Localizer localizer, string titleKey, string? introKey = null, params string[] lineKeys)
        : base(id, localizer)
    {
        this.titleKey = titleKey;
        this.introKey = introKey;
        foreach (var key in lineKeys)
        {
            Lines.Add(localizer.Get(key));
        }
    }

    /// <inheritdoc />
    public override string Title => Localizer.Get(titleKey);

    /// <inheritdoc />
    public override string Intro => introKey is null ? string.Empty : Localizer.Get(introKey);
}
