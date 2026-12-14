using System.Globalization;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Diagnostics;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Hardware;
using MediaFileClassifier.UseCases.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Diagnostics;

/// <summary>
/// A report built from a real library and log files (E19-S08-T02): no user path, file name, library, collection,
/// tag or saved-search name, or search text appears in it.
/// </summary>
public sealed class DiagnosticsReportFlowTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Report_FromEveryShapeOfLogLine_HasNoUserPathOrName()
    {
        await using var bed = await LibraryTestBed.CreateAsync();
        using var data = new TemporaryFolder();
        var now = bed.Clock.GetUtcNow();
        var item = bed.NewItem(42);
        await bed.Library.Items.AddAsync(item, Token);
        await bed.Library.Metadata.UpdateAsync(item.Id, metadata => metadata.AddTag(TagName.From("Bob's birthday"), now), Token);
        await bed.Library.Collections.AddAsync(Collection.Create("Holidays Italy", now), Token);
        await bed.Library.SavedSearches.AddAsync(
            SavedSearch.Create("Weekend trips", SavedSearchQuery.ForText("red car at the beach", null, SortMode.Relevance, descending: false), now), Token);
        var library = bed.Library.Layout.RootDirectory;
        var folder = bed.Folder.DisplayPath;
        var itemPath = Path.Combine(folder, "album", "IMG_00042.jpg");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var paths = new AppPaths(data.Path);
        WriteLog(
            paths,
            now,
            $"[INF] MediaFileClassifier.UseCases.Libraries: Opened library \"{library}\"",
            $"[INF] MediaFileClassifier.Infrastructure.AI: Analysing \"{itemPath}\" with SigLIP 2 on GPU",
            $"[ERR] MediaFileClassifier.Infrastructure.Media: Couldn't decode \"IMG_00042.jpg\" for the preview",
            $"System.IO.FileNotFoundException: Could not find file '{itemPath}'.",
            $"   at Reader.Open() in {Path.Combine(profile, "Secret Project", "notes.txt")}",
            "[WRN] MediaFileClassifier.UseCases.Collections: Created collection \"Holidays Italy\"",
            "[ERR] MediaFileClassifier.UseCases.Tags: SQLite Error 19: 'UNIQUE constraint failed' for Bob's birthday",
            "[ERR] MediaFileClassifier.Infrastructure.Search: fts5: syntax error near \"red car at the beach\"",
            "[INF] MediaFileClassifier.UseCases.SavedSearches: Saved search \"Weekend trips\" counted 3 items",
            $"[INF] MediaFileClassifier.UseCases.Monitoring: Watching {folder}",
            $"[INF] MediaFileClassifier.Ui: Signed in as {Environment.MachineName} user {Environment.UserName}");
        var builder = new DiagnosticsReportBuilder(
            new FakeHardwareInfo(),
            new LogFileReader(paths),
            new RedactionContextSource(new Settings(library, "Family album"), new Session(bed.Library), paths, NullLogger<RedactionContextSource>.Instance));

        var report = await builder.BuildAsync(
            "1.6.0 (a1b2c3d)",
            new DiagnosticsReportText("Last run started {0}", "Collected {0}", "-- log ({0}) --", "Names removed.", "No log."),
            lastRunStartedAt: null,
            before: null,
            now,
            Token);

        Assert.True(report.HasLog);
        string[] secrets =
        [
            library, folder, Path.GetFileName(folder), itemPath, "IMG_00042", "album", "Secret Project", "notes",
            "Holidays Italy", "Bob's birthday", "red car at the beach", "Weekend trips", "Family album",
            Environment.MachineName, profile,
        ];
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, report.Text, StringComparison.OrdinalIgnoreCase);
        }

        // The user's name is masked as a word; it may still be part of other words.
        Assert.Contains("user <user>", report.Text, StringComparison.Ordinal);
        Assert.Contains("Opened library \"<library>\"", report.Text, StringComparison.Ordinal);
        Assert.Contains("<file 1>.jpg", report.Text, StringComparison.Ordinal);
    }

    private static void WriteLog(AppPaths paths, DateTimeOffset now, params string[] entries)
    {
        Directory.CreateDirectory(paths.LogsDirectory);
        var time = now.ToString(LogFileReader.TimestampFormat, CultureInfo.InvariantCulture);
        File.WriteAllLines(
            Path.Combine(paths.LogsDirectory, "mfc-" + now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log"),
            entries.Select(entry => entry.StartsWith('[') ? time + " " + entry : entry));
    }

    private sealed class Settings(string library, string name) : ISettingsService
    {
        public AppSettings Current { get; } = new() { RecentLibraries = [new RecentLibrary(library, name, DateTimeOffset.UnixEpoch)] };

        public void Save(AppSettings settings) => throw new NotSupportedException();

        public AppSettings Update(Func<AppSettings, AppSettings> change) => throw new NotSupportedException();
    }

    private sealed class Session(IOpenLibrary library) : ILibrarySession
    {
        public event EventHandler? CurrentChanged
        {
            add { }
            remove { }
        }

        public IOpenLibrary? Current => library;

        public Task SetCurrentAsync(IOpenLibrary? library) => throw new NotSupportedException();
    }
}
