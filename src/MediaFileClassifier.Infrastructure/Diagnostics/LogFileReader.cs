using System.Globalization;
using MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;

namespace MediaFileClassifier.Infrastructure.Diagnostics;

/// <summary>
/// Reads the rolling log files <c>mfc-yyyyMMdd.log</c> in the logs folder, newest file first, until enough lines are
/// found (E19-S08). Each entry starts with its time, <c>2026-12-11 14:02:11.123 +01:00 [INF] …</c>; the lines below it
/// without a time (exception text, stack frames) are part of it. The files are opened shared, as the app writes the
/// newest one while it runs.
/// </summary>
/// <param name="paths">The app folders.</param>
public sealed class LogFileReader(IAppPaths paths) : ILogReader
{
    /// <summary>The time format at the start of every log entry, as the desktop head writes it.</summary>
    public const string TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff zzz";

    private const string FilePattern = "mfc-*.log";

    /// <inheritdoc />
    public IReadOnlyList<string> ReadLastLines(DateTimeOffset? from, DateTimeOffset? before, int maxLines)
    {
        if (maxLines <= 0 || !Directory.Exists(paths.LogsDirectory))
        {
            return [];
        }

        string[] files;
        try
        {
            // The date in the name sorts the files; a file of a day before the window can only hold older entries.
            files = Directory.GetFiles(paths.LogsDirectory, FilePattern);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        var collected = new List<string>();
        for (var i = files.Length - 1; i >= 0 && collected.Count < maxLines; i--)
        {
            if (from is { } start && FileDate(files[i]) is { } day && day < DateOnly.FromDateTime(start.LocalDateTime).AddDays(-1))
            {
                break;
            }

            collected.InsertRange(0, ReadEntries(files[i], from, before, maxLines - collected.Count));
        }

        return collected;
    }

    /// <summary>
    /// Reads the time at the start of a log line.
    /// </summary>
    /// <param name="line">The line.</param>
    /// <param name="time">The time, when the line starts an entry.</param>
    /// <returns>Whether the line starts an entry.</returns>
    public static bool TryReadTimestamp(string line, out DateTimeOffset time)
    {
        ArgumentNullException.ThrowIfNull(line);
        time = default;

        // "2026-12-11 14:02:11.123 +01:00" is 30 characters.
        return line.Length >= 30
            && DateTimeOffset.TryParseExact(line.AsSpan(0, 30), TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    private static DateOnly? FileDate(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        return name.Length >= 12 && DateOnly.TryParseExact(name.AsSpan(4, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : null;
    }

    // The last lines of the file in the window: only that many are kept while reading, so a large log isn't held whole.
    private static Queue<string> ReadEntries(string file, DateTimeOffset? from, DateTimeOffset? before, int maxLines)
    {
        var lines = new Queue<string>(Math.Min(maxLines, 1024));
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var inWindow = false;
            while (reader.ReadLine() is { } line)
            {
                if (TryReadTimestamp(line, out var time))
                {
                    inWindow = (from is null || time >= from) && (before is null || time < before);
                }

                if (inWindow)
                {
                    if (lines.Count == maxLines)
                    {
                        lines.Dequeue();
                    }

                    lines.Enqueue(line);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file being rolled or deleted: the report goes on with what it has.
        }

        return lines;
    }
}
