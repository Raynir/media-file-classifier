using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.UseCases.Diagnostics;

/// <summary>
/// The settings of crash reports and diagnostics (E19-S08).
/// </summary>
public static class DiagnosticsSettings
{
    /// <summary>
    /// Whether the app offers a crash report after a run that didn't close properly (D855). Off, no card is shown and no
    /// report is written; the unclean-exit markers are still cleared.
    /// </summary>
    public static readonly BooleanSetting OfferCrashReport = new(
        "diagnostics.offerCrashReport", SettingScope.App, SettingCategories.General, "Setting_OfferCrashReport", defaultValue: true)
    {
        HelpKey = "Setting_OfferCrashReport_Help",
        Order = 130,
    };
}
