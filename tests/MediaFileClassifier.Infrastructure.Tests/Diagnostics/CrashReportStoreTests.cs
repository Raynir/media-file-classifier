using MediaFileClassifier.Infrastructure.Diagnostics;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Testing.Files;

namespace MediaFileClassifier.Infrastructure.Tests.Diagnostics;

/// <summary>
/// Tests for the saved crash reports and their 30-day retention (E19-S08-T01, D855).
/// </summary>
public sealed class CrashReportStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Save_WritesTheReportInTheCrashReportsFolder_NamedAfterTheRun()
    {
        using var folder = new TemporaryFolder();
        var store = new CrashReportStore(new AppPaths(folder.Path));
        var startedAt = new DateTimeOffset(2026, 12, 11, 14, 2, 11, TimeSpan.Zero);

        var file = store.Save(startedAt, "report");

        Assert.Equal(Path.Combine(folder.Path, "logs", "crash-reports"), Path.GetDirectoryName(file));
        Assert.Equal("crash-" + startedAt.ToLocalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".txt", Path.GetFileName(file));
        Assert.Equal("report", File.ReadAllText(file));
        Assert.Single(Directory.GetFiles(store.Directory));
    }

    [Fact]
    public void Save_WhenTheReportCannotBeWritten_Throws_AndLeavesNoTemporaryFile()
    {
        using var folder = new TemporaryFolder();
        var store = new CrashReportStore(new AppPaths(folder.Path));
        var startedAt = new DateTimeOffset(2026, 12, 11, 14, 2, 11, TimeSpan.Zero);

        // A folder in the way of the report's name makes the final move fail.
        var name = "crash-" + startedAt.ToLocalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".txt";
        Directory.CreateDirectory(Path.Combine(store.Directory, name));

        var error = Record.Exception(() => store.Save(startedAt, "report"));

        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.Empty(Directory.GetFiles(store.Directory));
    }

    [Fact]
    public void DeleteOlderThan_DeletesOnlyOldReports_AndNothingElseInTheFolder()
    {
        using var folder = new TemporaryFolder();
        var store = new CrashReportStore(new AppPaths(folder.Path));
        var old = Create(store, "crash-20261101-100000.txt", Now.AddDays(-31));
        var recent = Create(store, "crash-20261201-100000.txt", Now.AddDays(-29));
        var notes = Create(store, "notes.txt", Now.AddDays(-60));
        var otherExtension = Create(store, "crash-20261001-100000.txtx", Now.AddDays(-60));

        var deleted = store.DeleteOlderThan(Now.AddDays(-30));

        Assert.Equal(1, deleted);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(notes));
        Assert.True(File.Exists(otherExtension));
    }

    [Fact]
    public void DeleteOlderThan_WithNoFolder_DeletesNothing()
    {
        using var folder = new TemporaryFolder();

        Assert.Equal(0, new CrashReportStore(new AppPaths(folder.Path)).DeleteOlderThan(Now));
    }

    private static string Create(CrashReportStore store, string name, DateTimeOffset written)
    {
        Directory.CreateDirectory(store.Directory);
        var file = Path.Combine(store.Directory, name);
        File.WriteAllText(file, "x");
        File.SetLastWriteTimeUtc(file, written.UtcDateTime);
        return file;
    }
}
