using MediaFileClassifier.Infrastructure.Diagnostics;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Testing.Files;

namespace MediaFileClassifier.Infrastructure.Tests.Diagnostics;

/// <summary>
/// Tests for reading the end of the log files (E19-S08).
/// </summary>
public sealed class LogFileReaderTests
{
    private static readonly TimeSpan Offset = TimeSpan.FromHours(1);

    [Fact]
    public void ReadLastLines_TakesTheWindowOfTheLastRun_WithTheExceptionLinesOfItsEntries()
    {
        using var folder = new TemporaryFolder();
        var paths = new AppPaths(folder.Path);
        Write(paths, "mfc-20261211.log",
            Entry(13, 0, "[INF] Earlier run"),
            Entry(14, 2, "[INF] Media File Classifier starting"),
            Entry(14, 7, "[FTL] Unhandled exception, terminating: True"),
            "System.AccessViolationException: boom",
            "   at Native.Run()",
            Entry(15, 0, "[INF] Media File Classifier starting (this run)"));

        var lines = new LogFileReader(paths).ReadLastLines(At(14, 2), At(15, 0), 200);

        Assert.Equal(
            [Entry(14, 2, "[INF] Media File Classifier starting"), Entry(14, 7, "[FTL] Unhandled exception, terminating: True"), "System.AccessViolationException: boom", "   at Native.Run()"],
            lines);
    }

    [Fact]
    public void ReadLastLines_KeepsTheNewestLines_AcrossDayFiles()
    {
        using var folder = new TemporaryFolder();
        var paths = new AppPaths(folder.Path);
        Write(paths, "mfc-20261210.log", Entry(23, 58, "[INF] one", day: 10), Entry(23, 59, "[INF] two", day: 10));
        Write(paths, "mfc-20261211.log", Entry(0, 1, "[INF] three"), Entry(0, 2, "[INF] four"));

        var lines = new LogFileReader(paths).ReadLastLines(null, null, 3);

        Assert.Equal([Entry(23, 59, "[INF] two", day: 10), Entry(0, 1, "[INF] three"), Entry(0, 2, "[INF] four")], lines);
    }

    [Fact]
    public void ReadLastLines_WithNoLogFolder_ReturnsNothing()
    {
        using var folder = new TemporaryFolder();

        Assert.Empty(new LogFileReader(new AppPaths(folder.Path)).ReadLastLines(null, null, 200));
    }

    [Fact]
    public void ReadLastLines_ReadsTheFileTheAppIsWriting()
    {
        using var folder = new TemporaryFolder();
        var paths = new AppPaths(folder.Path);
        Directory.CreateDirectory(paths.LogsDirectory);
        using var writer = new StreamWriter(new FileStream(Path.Combine(paths.LogsDirectory, "mfc-20261211.log"), FileMode.Create, FileAccess.Write, FileShare.Read));
        writer.WriteLine(Entry(14, 2, "[INF] open"));
        writer.Flush();

        Assert.Equal([Entry(14, 2, "[INF] open")], new LogFileReader(paths).ReadLastLines(null, null, 200));
    }

    private static DateTimeOffset At(int hour, int minute, int day = 11) => new(2026, 12, day, hour, minute, 0, Offset);

    private static string Entry(int hour, int minute, string text, int day = 11)
        => At(hour, minute, day).ToString(LogFileReader.TimestampFormat, System.Globalization.CultureInfo.InvariantCulture) + " " + text;

    private static void Write(AppPaths paths, string name, params string[] lines)
    {
        Directory.CreateDirectory(paths.LogsDirectory);
        File.WriteAllLines(Path.Combine(paths.LogsDirectory, name), lines);
    }
}
