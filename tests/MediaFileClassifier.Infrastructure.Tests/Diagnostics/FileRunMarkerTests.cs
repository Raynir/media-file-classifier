using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Diagnostics;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Infrastructure.Tests.Diagnostics;

/// <summary>
/// Tests for the unclean-exit markers (E19-S08-T01, D851).
/// </summary>
public sealed class FileRunMarkerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 14, 2, 11, TimeSpan.Zero);

    [Fact]
    public void Begin_AfterACleanExit_FindsNoUncleanExit()
    {
        using var folder = new TemporaryFolder();
        var paths = new AppPaths(folder.Path);
        var first = Marker(paths, Start, processId: 100, running: []);
        first.Begin("1.6.0 (a1b2c3d)");
        first.MarkCleanExit();

        var second = Marker(paths, Start.AddHours(1), processId: 200, running: []);
        second.Begin("1.6.0 (a1b2c3d)");

        Assert.Empty(second.UncleanExits);
    }

    [Fact]
    public void Begin_AfterARunEndedWithoutACleanExit_FindsIt_AndAcknowledgeClearsIt()
    {
        using var folder = new TemporaryFolder();
        var paths = new AppPaths(folder.Path);
        Marker(paths, Start, processId: 100, running: []).Begin("1.5.0 (0000001)");

        var second = Marker(paths, Start.AddHours(1), processId: 200, running: []);
        second.Begin("1.6.0 (a1b2c3d)");
        second.Acknowledge();
        second.MarkCleanExit();
        var third = Marker(paths, Start.AddHours(2), processId: 300, running: []);
        third.Begin("1.6.0 (a1b2c3d)");

        var exit = Assert.Single(second.UncleanExits);
        Assert.Equal(Start, exit.StartedAt);
        Assert.Equal("1.5.0 (0000001)", exit.Version);
        Assert.Empty(third.UncleanExits);
    }

    [Fact]
    public void Begin_WhileAnotherWindowRuns_LeavesItsMarkerAlone()
    {
        using var folder = new TemporaryFolder();
        var paths = new AppPaths(folder.Path);
        Marker(paths, Start, processId: 100, running: [100]).Begin("1.6.0");

        var second = Marker(paths, Start.AddMinutes(5), processId: 200, running: [100]);
        second.Begin("1.6.0");
        second.Acknowledge();

        Assert.Empty(second.UncleanExits);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(folder.Path, AppDataEntries.RunMarkersFolderName)).Length);
    }

    [Fact]
    public void Begin_WithSeveralUncleanExits_ListsThemOldestFirst()
    {
        using var folder = new TemporaryFolder();
        var paths = new AppPaths(folder.Path);
        Marker(paths, Start.AddHours(1), processId: 101, running: []).Begin("1.6.0");
        Marker(paths, Start, processId: 100, running: []).Begin("1.5.0");

        var current = Marker(paths, Start.AddHours(2), processId: 200, running: []);
        current.Begin("1.6.0");

        Assert.Equal([Start, Start.AddHours(1)], current.UncleanExits.Select(exit => exit.StartedAt));
    }

    [Theory]
    [InlineData("{\"startedAt\":")]
    [InlineData("[]")]
    [InlineData("{\"startedAt\":5}")]
    [InlineData("{\"startedAt\":\"2026-12-14T09:00:00+00:00\",\"processId\":\"x\"}")]
    public void Begin_WithAMarkerCutShortOrDamaged_CountsItAsAnUncleanExit(string content)
    {
        using var folder = new TemporaryFolder();
        var directory = Directory.CreateDirectory(Path.Combine(folder.Path, AppDataEntries.RunMarkersFolderName)).FullName;
        File.WriteAllText(Path.Combine(directory, "100-abc.json"), content);

        var marker = Marker(new AppPaths(folder.Path), Start, processId: 200, running: []);
        marker.Begin("1.6.0");

        Assert.Equal("unknown", Assert.Single(marker.UncleanExits).Version);
    }

    [Fact]
    public void Acknowledge_KeepsThisRunsOwnMarker_AndMarkCleanExitRemovesIt()
    {
        using var folder = new TemporaryFolder();
        var marker = Marker(new AppPaths(folder.Path), Start, processId: 200, running: []);
        marker.Begin("1.6.0");
        var directory = Path.Combine(folder.Path, AppDataEntries.RunMarkersFolderName);

        marker.Acknowledge();
        var afterAcknowledge = Directory.GetFiles(directory).Length;
        marker.MarkCleanExit();
        marker.MarkCleanExit();

        Assert.Equal(1, afterAcknowledge);
        Assert.Empty(Directory.GetFiles(directory));
        Assert.Equal(Start, marker.StartedAt);
    }

    [Fact]
    public void MarkCleanExit_BeforeBegin_DoesNothing()
    {
        using var folder = new TemporaryFolder();
        var marker = Marker(new AppPaths(folder.Path), Start, processId: 200, running: []);

        marker.MarkCleanExit();

        Assert.Null(marker.StartedAt);
        Assert.Null(marker.Problem);
    }

    [Fact]
    public void Begin_WhenTheFolderCannotBeCreated_RecordsTheProblem_AndDoesNotThrow()
    {
        using var folder = new TemporaryFolder();

        // A file where the markers folder should be.
        File.WriteAllText(Path.Combine(folder.Path, AppDataEntries.RunMarkersFolderName), string.Empty);
        var marker = Marker(new AppPaths(folder.Path), Start, processId: 200, running: []);

        marker.Begin("1.6.0");
        marker.MarkCleanExit();

        Assert.NotNull(marker.Problem);
        Assert.Empty(marker.UncleanExits);
    }

    private static FileRunMarker Marker(AppPaths paths, DateTimeOffset now, int processId, int[] running)
        => new(paths, new ManualClock(now), processId, now.AddSeconds(-1), (id, _) => running.Contains(id));
}
