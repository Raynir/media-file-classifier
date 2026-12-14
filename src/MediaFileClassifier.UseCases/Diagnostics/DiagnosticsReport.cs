namespace MediaFileClassifier.UseCases.Diagnostics;

/// <summary>
/// The localized lines of a report (E19-S08, design section 9). The rest of a report is technical and in English.
/// </summary>
/// <param name="LastRun">"Last run started {0}, ended without a clean exit".</param>
/// <param name="Collected">"Diagnostics collected {0}".</param>
/// <param name="LogHeader">"── log (last {0} lines) ──".</param>
/// <param name="Legend">The line saying names and paths were removed.</param>
/// <param name="NoLog">"No log was found for the last run.".</param>
public sealed record DiagnosticsReportText(string LastRun, string Collected, string LogHeader, string Legend, string NoLog);

/// <summary>
/// A redacted report.
/// </summary>
/// <param name="Text">The text, exactly as shown, copied and saved.</param>
/// <param name="HasLog">Whether any log lines were found.</param>
public sealed record DiagnosticsReport(string Text, bool HasLog);

/// <summary>
/// The crash report of the newest run that ended without a clean exit (E19-S08-T01).
/// </summary>
/// <param name="StartedAt">When that run started.</param>
/// <param name="Version">The version that ran.</param>
/// <param name="Report">The redacted report.</param>
/// <param name="FilePath">Where it was saved in <c>logs\crash-reports</c>, or <see langword="null"/> if saving failed.</param>
public sealed record CrashReport(DateTimeOffset StartedAt, string Version, DiagnosticsReport Report, string? FilePath);
