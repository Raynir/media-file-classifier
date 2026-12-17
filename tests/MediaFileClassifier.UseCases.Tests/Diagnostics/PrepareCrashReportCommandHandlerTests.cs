using MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Testing.Hardware;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Diagnostics;
using MediaFileClassifier.UseCases.Diagnostics.CollectDiagnostics;
using MediaFileClassifier.UseCases.Diagnostics.PrepareCrashReport;
using MediaFileClassifier.UseCases.Tests.Libraries;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.Diagnostics;

/// <summary>
/// Tests for preparing the crash report at startup (E19-S08-T01) and collecting diagnostics (E19-S08-T03).
/// </summary>
public sealed class PrepareCrashReportCommandHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LastRun = Now.AddHours(-3);
    private static readonly DiagnosticsReportText Text = new("Last run started {0}, ended without a clean exit", "Diagnostics collected {0}", "-- log (last {0} lines) --", "Names were removed.", "No log was found for the last run.");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Handle_AfterAnUncleanExit_SavesTheRedactedReport_AndClearsTheMarker()
    {
        var bed = new Bed(exits: [new UncleanExit(LastRun, "1.6.0 (a1b2c3d)")]);
        bed.Logs.Lines = [@"2026-12-14 06:00:00.000 +00:00 [FTL] X: Unhandled exception while analysing ""D:\Kids\Ann.jpg"""];

        var report = await bed.Handler.Handle(new PrepareCrashReportCommand(Text), Token);

        Assert.NotNull(report);
        Assert.Equal(LastRun, report.StartedAt);
        Assert.Equal("1.6.0 (a1b2c3d)", report.Version);
        Assert.True(report.Report.HasLog);
        Assert.StartsWith("Media File Classifier 1.6.0 (a1b2c3d)", report.Report.Text, StringComparison.Ordinal);
        Assert.Contains(@"""D:\<folder 1>\<file 1>.jpg""", report.Report.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Kids", report.Report.Text, StringComparison.Ordinal);
        Assert.Contains("Names were removed.", report.Report.Text, StringComparison.Ordinal);
        Assert.Equal((LastRun, (DateTimeOffset?)Now.AddMinutes(-1)), (bed.Logs.From, bed.Logs.Before));
        Assert.Equal(report.Report.Text, Assert.Single(bed.Store.Saved).Text);
        Assert.Equal("saved.txt", report.FilePath);
        Assert.True(bed.Marker.Acknowledged);
    }

    [Fact]
    public async Task Handle_WithSeveralUncleanExits_ReportsTheNewest()
    {
        var bed = new Bed(exits: [new UncleanExit(LastRun.AddDays(-1), "1.5.0"), new UncleanExit(LastRun, "1.6.0")]);

        var report = await bed.Handler.Handle(new PrepareCrashReportCommand(Text), Token);

        Assert.Equal(LastRun, report?.StartedAt);
    }

    [Fact]
    public async Task Handle_WithTheOfferOff_WritesNoReport_ButClearsTheMarker()
    {
        var bed = new Bed(exits: [new UncleanExit(LastRun, "1.6.0")]);
        bed.Settings.SetValue(DiagnosticsSettings.OfferCrashReport, false);

        var report = await bed.Handler.Handle(new PrepareCrashReportCommand(Text), Token);

        Assert.Null(report);
        Assert.Empty(bed.Store.Saved);
        Assert.True(bed.Marker.Acknowledged);
    }

    [Fact]
    public async Task Handle_AfterACleanExit_OffersNothing_AndDeletesReportsOlderThan30Days()
    {
        var bed = new Bed(exits: []);

        var report = await bed.Handler.Handle(new PrepareCrashReportCommand(Text), Token);

        Assert.Null(report);
        Assert.Equal(Now.AddDays(-30), bed.Store.Cutoff);
    }

    [Fact]
    public async Task Handle_WithNoLog_SaysSo_AndStillSaves()
    {
        var bed = new Bed(exits: [new UncleanExit(LastRun, "1.6.0")]);

        var report = await bed.Handler.Handle(new PrepareCrashReportCommand(Text), Token);

        Assert.False(report!.Report.HasLog);
        Assert.Contains("No log was found for the last run.", report.Report.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Handle_WhenSavingFails_StillOffersTheReport()
    {
        var bed = new Bed(exits: [new UncleanExit(LastRun, "1.6.0")]);
        bed.Store.Failure = new IOException("disk full");

        var report = await bed.Handler.Handle(new PrepareCrashReportCommand(Text), Token);

        Assert.NotNull(report);
        Assert.Null(report.FilePath);
        Assert.True(bed.Marker.Acknowledged);
    }

    [Fact]
    public async Task CollectDiagnostics_ReadsTheCurrentLog_WithTheCollectionTime()
    {
        var bed = new Bed(exits: []);
        bed.Logs.Lines = [@"2026-12-14 09:00:00.000 +00:00 [INF] X: Watching ""C:\Photos\Ann"""];

        var report = await new CollectDiagnosticsQueryHandler(bed.Builder, bed.Clock).Handle(new CollectDiagnosticsQuery("1.6.0 (a1b2c3d)", Text), Token);

        Assert.Contains("Diagnostics collected", report.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Last run", report.Text, StringComparison.Ordinal);
        Assert.Contains(@"""C:\<folder 1>\<folder 2>""", report.Text, StringComparison.Ordinal);
        Assert.Equal((null, null), (bed.Logs.From, bed.Logs.Before));
    }

    private sealed class Bed
    {
        public Bed(IReadOnlyList<UncleanExit> exits)
        {
            Marker = new FakeRunMarker(exits, Now.AddMinutes(-1));
            Builder = new DiagnosticsReportBuilder(
                new FakeHardwareInfo(),
                Logs,
                new RedactionContextSource(new FakeSettingsService(), new FakeLibrarySession(), new Paths(), NullLogger<RedactionContextSource>.Instance));
            Handler = new PrepareCrashReportCommandHandler(Marker, Store, Builder, Settings, Clock, NullLogger<PrepareCrashReportCommandHandler>.Instance);
        }

        public ManualClock Clock { get; } = new(Now);

        public FakeRunMarker Marker { get; }

        public FakeStore Store { get; } = new();

        public FakeLogs Logs { get; } = new();

        public InMemorySettingsStore Settings { get; } = new();

        public DiagnosticsReportBuilder Builder { get; }

        public PrepareCrashReportCommandHandler Handler { get; }
    }

    private sealed class FakeRunMarker(IReadOnlyList<UncleanExit> exits, DateTimeOffset startedAt) : IRunMarker
    {
        public DateTimeOffset? StartedAt => startedAt;

        public IReadOnlyList<UncleanExit> UncleanExits => exits;

        public bool Acknowledged { get; private set; }

        public void Begin(string version)
        {
        }

        public void MarkCleanExit()
        {
        }

        public void Acknowledge() => Acknowledged = true;
    }

    private sealed class FakeStore : ICrashReportStore
    {
        public List<(DateTimeOffset StartedAt, string Text)> Saved { get; } = [];

        public DateTimeOffset? Cutoff { get; private set; }

        public Exception? Failure { get; set; }

        public string Directory => "reports";

        public string Save(DateTimeOffset startedAt, string text)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Saved.Add((startedAt, text));
            return "saved.txt";
        }

        public int DeleteOlderThan(DateTimeOffset cutoff)
        {
            Cutoff = cutoff;
            return 0;
        }
    }

    private sealed class FakeLogs : ILogReader
    {
        public IReadOnlyList<string> Lines { get; set; } = [];

        public DateTimeOffset? From { get; private set; }

        public DateTimeOffset? Before { get; private set; }

        public IReadOnlyList<string> ReadLastLines(DateTimeOffset? from, DateTimeOffset? before, int maxLines)
        {
            (From, Before) = (from, before);
            return Lines;
        }
    }

    private sealed class Paths : IAppPaths
    {
        public string DataDirectory => @"C:\Data\MediaFileClassifier";

        public string CacheDirectory => @"C:\Data\MediaFileClassifier\cache";

        public string LogsDirectory => @"C:\Data\MediaFileClassifier\logs";

        public string SettingsFile => @"C:\Data\MediaFileClassifier\settings.json";
    }
}
