namespace MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;

/// <summary>
/// The saved crash reports in <c>logs\crash-reports</c> (E19-S08, D855): one redacted text file per unclean exit,
/// kept for <see cref="RetentionDays"/> days.
/// </summary>
public interface ICrashReportStore
{
    /// <summary>
    /// How long a saved report is kept.
    /// </summary>
    const int RetentionDays = 30;

    /// <summary>
    /// Gets the folder the reports are saved in.
    /// </summary>
    string Directory { get; }

    /// <summary>
    /// Saves a report, named after the time the run started, e.g. <c>crash-20261211-140211.txt</c>. A report of the
    /// same run is replaced.
    /// </summary>
    /// <param name="startedAt">When the run that ended uncleanly started.</param>
    /// <param name="text">The redacted report.</param>
    /// <returns>The full path of the file.</returns>
    string Save(DateTimeOffset startedAt, string text);

    /// <summary>
    /// Deletes the reports last written before a time. Only the store's own <c>crash-*.txt</c> files are touched.
    /// </summary>
    /// <param name="cutoff">Reports older than this go.</param>
    /// <returns>How many were deleted.</returns>
    int DeleteOlderThan(DateTimeOffset cutoff);
}
