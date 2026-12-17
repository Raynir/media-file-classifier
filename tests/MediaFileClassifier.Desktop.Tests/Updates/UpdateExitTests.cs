using MediaFileClassifier.Desktop.Updates;
using MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;
using MediaFileClassifier.Infrastructure.Abstractions.Updates;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Desktop.Tests.Updates;

public sealed class UpdateExitTests
{
    [Fact]
    public void CompleteCleanExit_MarksTheRunCleanBeforeTheInstallerIsStarted()
    {
        var events = new List<string>();
        var updater = new OrderRecordingUpdater(events) { Downloaded = new AvailableUpdate("1.7.0", null, 1, null, new Uri("https://example.test/r")) };
        using var service = new UpdateService(updater, new InMemorySettingsStore(), new ManualClock());

        UpdateExit.CompleteCleanExit(new RecordingMarker(events), service);

        Assert.Equal(["marker.clean", "installer.apply"], events);
    }

    [Fact]
    public void CompleteCleanExit_WithNoUpdateDownloaded_OnlyMarksTheRunClean()
    {
        var events = new List<string>();
        using var service = new UpdateService(new OrderRecordingUpdater(events), new InMemorySettingsStore(), new ManualClock());

        UpdateExit.CompleteCleanExit(new RecordingMarker(events), service);

        Assert.Equal(["marker.clean"], events);
    }

    private sealed class OrderRecordingUpdater(List<string> events) : IAppUpdater
    {
        public bool CanUpdate => true;

        public string CurrentVersion => "1.6.0";

        public AvailableUpdate? Downloaded { get; init; }

        public Task<AvailableUpdate?> CheckAsync(UpdateChannel channel, CancellationToken cancellationToken) => Task.FromResult<AvailableUpdate?>(null);

        public Task DownloadAsync(AvailableUpdate update, IProgress<int>? progress, CancellationToken cancellationToken) => Task.CompletedTask;

        public string? CurrentReleaseNotes() => null;

        public void ApplyAfterExit(bool restart) => events.Add("installer.apply");
    }

    private sealed class RecordingMarker(List<string> events) : IRunMarker
    {
        public DateTimeOffset? StartedAt => null;

        public IReadOnlyList<UncleanExit> UncleanExits => [];

        public void Begin(string version)
        {
        }

        public void MarkCleanExit() => events.Add("marker.clean");

        public void Acknowledge()
        {
        }
    }
}
