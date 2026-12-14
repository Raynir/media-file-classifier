using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Diagnostics;

namespace MediaFileClassifier.Ui.Diagnostics;

/// <summary>
/// The localized lines of a report (E19-S08, design section 9).
/// </summary>
public static class DiagnosticsTexts
{
    /// <summary>
    /// Gets the lines in the current language.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <returns>The lines.</returns>
    public static DiagnosticsReportText From(Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return new DiagnosticsReportText(
            localizer.Get("Report_Header_LastRun"),
            localizer.Get("Report_Header_Collected"),
            localizer.Get("Report_LogHeader"),
            localizer.Get("Report_Legend"),
            localizer.Get("Crash_NoLog"));
    }
}
