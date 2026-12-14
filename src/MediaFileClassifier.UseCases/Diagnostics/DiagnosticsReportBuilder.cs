using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;

namespace MediaFileClassifier.UseCases.Diagnostics;

/// <summary>
/// Puts a report together (E19-S08, D853): the app version and commit, Windows version, runtime, a hardware summary,
/// the last-run line (or when it was collected), a line saying names and paths were removed, and the last
/// <see cref="LogLineCount"/> log lines, redacted. Nothing else: no settings, file lists or library statistics.
/// </summary>
/// <param name="hardware">The detected hardware.</param>
/// <param name="logs">Reads the log files.</param>
/// <param name="contexts">Gathers what to redact.</param>
public sealed class DiagnosticsReportBuilder(IHardwareInfo hardware, ILogReader logs, RedactionContextSource contexts)
{
    /// <summary>
    /// How many log lines a report holds.
    /// </summary>
    public const int LogLineCount = 200;

    private const double Gigabyte = 1024 * 1024 * 1024;

    /// <summary>
    /// Builds a report.
    /// </summary>
    /// <param name="version">The version text of the run the report is about, e.g. <c>1.6.0 (a1b2c3d)</c>.</param>
    /// <param name="text">The localized lines.</param>
    /// <param name="lastRunStartedAt">For a crash report, when the run started; <see langword="null"/> for diagnostics.</param>
    /// <param name="before">Log entries at or after this time are left out: the start of this run, for a crash report.</param>
    /// <param name="now">For diagnostics, the time they are collected.</param>
    /// <param name="cancellationToken">Cancels the gathering.</param>
    /// <returns>The redacted report.</returns>
    public async Task<DiagnosticsReport> BuildAsync(
        string version,
        DiagnosticsReportText text,
        DateTimeOffset? lastRunStartedAt,
        DateTimeOffset? before,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);

        var redactor = new ReportRedactor(await contexts.GetAsync(cancellationToken).ConfigureAwait(false));
        var lines = logs.ReadLastLines(lastRunStartedAt, before, LogLineCount);
        var report = new StringBuilder();
        report.AppendLine(CultureInfo.InvariantCulture, $"Media File Classifier {version}");
        report.AppendLine(CultureInfo.InvariantCulture, $"{RuntimeInformation.OSDescription} · {RuntimeInformation.ProcessArchitecture} · {RuntimeInformation.FrameworkDescription}");
        AppendHardware(report);
        report.AppendLine(lastRunStartedAt is { } started
            ? Format(text.LastRun, started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
            : Format(text.Collected, now.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
        report.AppendLine(text.Legend);
        report.AppendLine(Format(text.LogHeader, LogLineCount));
        if (lines.Count == 0)
        {
            report.AppendLine(text.NoLog);
        }

        foreach (var line in lines)
        {
            report.AppendLine(redactor.Redact(line));
        }

        return new DiagnosticsReport(report.ToString(), lines.Count > 0);
    }

    private static string Format(string format, object value) => string.Format(CultureInfo.CurrentCulture, format, value);

    private void AppendHardware(StringBuilder report)
    {
        var profile = hardware.Profile;
        var gpus = profile.Gpus.Count == 0
            ? "none found"
            : string.Join("; ", profile.Gpus.Select(gpu => string.Create(CultureInfo.InvariantCulture, $"{gpu.Name} ({gpu.Vendor}, {gpu.DedicatedMemoryBytes / Gigabyte:0.0} GB)")));
        report.AppendLine(CultureInfo.InvariantCulture, $"Hardware: {profile.LogicalProcessorCount} logical processors, {profile.TotalMemoryBytes / Gigabyte:0.0} GB memory; GPUs: {gpus}");
        report.AppendLine(CultureInfo.InvariantCulture, $"Execution provider: {hardware.PreferredExecutionProvider} on {hardware.PreferredGpu?.Name ?? "the CPU"}, parallelism {hardware.DefaultParallelism}");
    }
}
