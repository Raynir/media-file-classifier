using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.Ui.Setup;

/// <summary>
/// The setup wizard's state (E19-S07, D843, D844): app settings in <c>settings.json</c>, so each computer keeps its
/// own. The wizard edits them itself, so they aren't registered as generated controls.
/// </summary>
public static class SetupWizardSettings
{
    /// <summary>
    /// Whether the first-run wizard was finished, skipped or dismissed. Once set, it never shows on its own again.
    /// </summary>
    public static readonly BooleanSetting Completed = new(
        "setup.completed", SettingScope.App, SettingCategories.General, "Wizard_Steps", defaultValue: false);

    /// <summary>
    /// The step the unfinished first-run wizard was on, e.g. <c>Models</c>, or empty when it never started. The wizard
    /// resumes there, and the welcome screen offers to finish setting up.
    /// </summary>
    public static readonly TextSetting Step = new(
        "setup.step", SettingScope.App, SettingCategories.General, "Wizard_Steps", string.Empty);
}
