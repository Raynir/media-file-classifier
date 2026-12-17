namespace MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;

/// <summary>
/// Reads the end of the app's own log files, for crash reports and "Copy diagnostics" (E19-S08).
/// </summary>
public interface ILogReader
{
    /// <summary>
    /// Reads the last lines of the log entries written in a time window, oldest first. Lines without a time of their
    /// own (exception text and stack frames) belong to the entry above them.
    /// </summary>
    /// <param name="from">The earliest entry to include, or <see langword="null"/> for no lower bound.</param>
    /// <param name="before">Entries at or after this time are left out, or <see langword="null"/> for none.</param>
    /// <param name="maxLines">How many lines to return at most.</param>
    /// <returns>The lines, possibly none; never throws for a missing or locked file.</returns>
    IReadOnlyList<string> ReadLastLines(DateTimeOffset? from, DateTimeOffset? before, int maxLines);
}
