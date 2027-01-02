using MediaFileClassifier.Infrastructure.Abstractions.Updates;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.Updates;
using MediaFileClassifier.Ui.About;
using MediaFileClassifier.Ui.StatusBar;
using MediaFileClassifier.Ui.Updates;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Ui.Tests.Updates;

/// <summary>
/// The update status segment and the two Settings › Updates sections.
/// </summary>
public sealed class UpdateSegmentsAndSectionsTests : IDisposable
{
    private readonly FakeAppUpdater updater = new() { Next = new AvailableUpdate("1.7.0", null, 4_000_000, null, new Uri("https://example.test/r")) };
    private readonly InMemorySettingsStore settings = new();
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero));
    private readonly UpdateService service;
    private readonly UpdateRestart restart;
    private readonly UpdateViewModel card;
    private readonly StatusBarSegment segment;

    public UpdateSegmentsAndSectionsTests()
    {
        var localizer = TestLocalizer.EnUs();
        service = new UpdateService(updater, settings, clock);
        restart = new UpdateRestart(service, () => new RecordingExit(), new RecordingNotifications(), localizer, clock, action => action(), new CountingJobs());
        card = new UpdateViewModel(service, restart, settings, localizer, post: action => action());
        var statusBar = new StatusBarViewModel([new UpdateStatusSegment(service, card, localizer, action => action())]);
        segment = Assert.Single(statusBar.Right, s => s.Id == UpdateStatusSegment.SegmentId);
    }

    public void Dispose()
    {
        card.Dispose();
        restart.Dispose();
        service.Dispose();
    }

    [Fact]
    public void Segment_IsHiddenWhileNothingIsPending() => Assert.False(segment.IsVisible);

    [Fact]
    public async Task Segment_FollowsTheUpdateFromAvailableThroughDownloadingToReady()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);

        Assert.True(segment.IsVisible);
        Assert.Equal("Update available", segment.Text);
        Assert.Equal("Icon.Download", segment.IconKey);
        Assert.Contains("1.7.0", segment.ToolTip!, StringComparison.Ordinal);

        updater.HoldDownloads();
        service.StartDownload();
        await TestWait.UntilAsync(() => segment.Text!.Contains("40", StringComparison.Ordinal), () => $"text '{segment.Text}'");

        updater.ReleaseDownload();

        // The service sets Ready before it raises Changed, and the segment follows on the download's thread, so wait for
        // the segment itself, not for the state (MFC-1167).
        await TestWait.UntilAsync(() => segment.Text == "Restart to update", () => $"text '{segment.Text}', state {service.State}");
        Assert.Equal(UpdateState.Ready, service.State);
        Assert.Equal("Icon.Restart", segment.IconKey);
    }

    [Fact]
    public async Task Segment_ASkippedReleaseHidesIt()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);

        service.Skip();

        Assert.False(segment.IsVisible);
    }

    [Fact]
    public async Task Segment_WhileWaitingForJobs_SaysSo()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);
        service.SetWaitingForJobs(true);

        Assert.NotEqual("Update available", segment.Text);
        Assert.Contains("jobs", segment.Text!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void VersionSection_ShowsTheVersionAndWhetherTheBuildCannotUpdate()
    {
        var section = new UpdatesVersionSectionViewModel(service, new AppVersion("1.6.0", null));
        Assert.False(section.IsNotInstalled);
        Assert.Contains("1.6.0", section.VersionText, StringComparison.Ordinal);

        updater.CanUpdate = false;
        Assert.True(section.IsNotInstalled);
    }

    [Fact]
    public void StatusSection_ShowsTheNoticesTheSettingsCallFor()
    {
        var section = new UpdatesStatusSectionViewModel(service, card, settings, TestLocalizer.EnUs(), action => action());
        Assert.True(section.CanCheck);
        Assert.False(section.ShowsChecksOff);
        Assert.False(section.ShowsBetaWarning);
        Assert.False(section.ShowsAhead);

        settings.SetValue(UpdateSettings.CheckAutomatically, false);
        Assert.True(section.ShowsChecksOff);

        settings.SetValue(UpdateSettings.Channel, UpdateChannel.Beta);
        Assert.True(section.ShowsBetaWarning);
    }

    [Theory]
    [InlineData(true, UpdateChannel.Stable, true)]
    [InlineData(false, UpdateChannel.Stable, false)]
    [InlineData(false, UpdateChannel.Beta, true)]
    public void StatusSection_HasContentOnlyWhileItHasSomethingToSay(bool canUpdate, UpdateChannel channel, bool expected)
    {
        updater.CanUpdate = canUpdate;
        updater.CurrentVersion = "1.7.0";
        var section = new UpdatesStatusSectionViewModel(service, card, settings, TestLocalizer.EnUs(), action => action());

        settings.SetValue(UpdateSettings.Channel, channel);

        Assert.Equal(expected, section.HasContent);
    }

    [Fact]
    public void StatusSection_OnABetaBuildFollowingStable_SaysTheBuildIsAhead()
    {
        updater.CurrentVersion = "1.7.0-beta.2";
        var section = new UpdatesStatusSectionViewModel(service, card, settings, TestLocalizer.EnUs(), action => action());

        Assert.True(section.ShowsAhead);
        Assert.Contains("1.7.0-beta.2", section.AheadText, StringComparison.Ordinal);

        settings.SetValue(UpdateSettings.Channel, UpdateChannel.Beta);
        Assert.False(section.ShowsAhead);
    }

    [Fact]
    public async Task StatusSection_RaisesChangesWhenTheSettingsChange_AndShowsTheLastCheck()
    {
        var section = new UpdatesStatusSectionViewModel(service, card, settings, TestLocalizer.EnUs(), action => action());
        var changed = new List<string?>();
        section.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var never = section.LastCheckedText;

        settings.SetValue(UpdateSettings.CheckAutomatically, false);
        await service.CheckNowAsync(TestContext.Current.CancellationToken);

        Assert.Contains(nameof(UpdatesStatusSectionViewModel.ShowsChecksOff), changed);
        Assert.Contains(nameof(UpdatesStatusSectionViewModel.LastCheckedText), changed);
        Assert.NotEqual(never, section.LastCheckedText);
    }

    [Fact]
    public void StatusSection_WhenTheBuildCannotUpdate_CannotCheckAndShowsNoChecksOffNotice()
    {
        updater.CanUpdate = false;
        settings.SetValue(UpdateSettings.CheckAutomatically, false);
        var section = new UpdatesStatusSectionViewModel(service, card, settings, TestLocalizer.EnUs(), action => action());

        Assert.False(section.CanCheck);
        Assert.False(section.ShowsChecksOff);
    }
}
