using MediaFileClassifier.Infrastructure.Abstractions.Updates;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.Updates;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.UseCases.Tests.Updates;

public sealed class UpdateServiceTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeAppUpdater updater = new() { Next = Release("1.7.0") };
    private readonly InMemorySettingsStore settings = new();
    private readonly ManualClock clock = new(Start);
    private readonly FakeRunningAppCopies copies = new();
    private readonly UpdateService service;
    private readonly List<AvailableUpdate> announced = [];

    public UpdateServiceTests()
    {
        service = new UpdateService(updater, settings, clock, copies);
        service.Announced += (_, update) =>
        {
            lock (announced)
            {
                announced.Add(update);
            }
        };
    }

    public void Dispose() => service.Dispose();

    [Fact]
    public async Task Start_ChecksAtOnceAndAnnouncesTheReleaseOnce()
    {
        service.Start();
        await WaitForChecksAsync(1);
        await WaitForAnnouncementsAsync(1);

        Assert.Equal(UpdateState.Available, service.State);
        Assert.Equal("1.7.0", service.Update?.Version);
        Assert.Equal("1.7.0", Assert.Single(Announced()).Version);
        Assert.Equal(Start, service.LastCheckedAt);
    }

    [Fact]
    public async Task Tick_BeforeADayHasPassed_DoesNotCheckAgain()
    {
        service.Start();
        await WaitForChecksAsync(1);

        clock.Advance(UpdateService.CheckInterval - TimeSpan.FromHours(1));
        await DrainAsync();

        Assert.Single(updater.Checks);
    }

    [Fact]
    public async Task Tick_AfterADay_ChecksAgainButDoesNotAnnounceTheSameVersionTwice()
    {
        service.Start();
        await WaitForChecksAsync(1);
        await WaitForAnnouncementsAsync(1);

        clock.Advance(UpdateService.CheckInterval);
        await WaitForChecksAsync(2);

        Assert.Single(Announced());
    }

    [Fact]
    public async Task Tick_AfterADay_AnnouncesANewerRelease()
    {
        service.Start();
        await WaitForAnnouncementsAsync(1);

        updater.Next = Release("1.7.1");
        clock.Advance(UpdateService.CheckInterval);
        await WaitForAnnouncementsAsync(2);

        Assert.Equal(["1.7.0", "1.7.1"], Announced().Select(update => update.Version));
    }

    [Fact]
    public async Task Start_WithAutomaticChecksOff_NeverChecks()
    {
        settings.SetValue(UpdateSettings.CheckAutomatically, false);

        service.Start();
        clock.Advance(UpdateService.CheckInterval * 2);
        await DrainAsync();

        Assert.Empty(updater.Checks);
        Assert.Equal(UpdateState.None, service.State);
    }

    [Fact]
    public async Task CheckAutomatically_TurnedBackOnAfterADay_ChecksAtOnce()
    {
        settings.SetValue(UpdateSettings.CheckAutomatically, false);
        service.Start();
        clock.Advance(UpdateService.CheckInterval * 2);

        settings.SetValue(UpdateSettings.CheckAutomatically, true);

        await WaitForChecksAsync(1);
    }

    [Fact]
    public async Task Start_WhenTheBuildCannotUpdate_NeverChecks()
    {
        updater.CanUpdate = false;

        service.Start();
        clock.Advance(UpdateService.CheckInterval);
        await DrainAsync();

        Assert.Empty(updater.Checks);
        Assert.False(service.CanUpdate);
    }

    [Fact]
    public async Task Channel_Changed_ChecksAgainAtOnceOnTheNewChannel()
    {
        service.Start();
        await WaitForChecksAsync(1);

        settings.SetValue(UpdateSettings.Channel, UpdateChannel.Beta);
        await WaitForChecksAsync(2);

        Assert.Equal([UpdateChannel.Stable, UpdateChannel.Beta], updater.Checks);
    }

    [Fact]
    public async Task Skip_SkippedReleaseIsNotAnnouncedButAManualCheckStillFindsIt()
    {
        settings.SetValue(UpdateSettings.SkippedVersion, "1.7.0");

        service.Start();
        await WaitForChecksAsync(1);
        await DrainAsync();

        Assert.Empty(Announced());
        Assert.True(service.IsSkipped);
        Assert.False(service.HasPending);

        var found = await service.CheckNowAsync(TestContext.Current.CancellationToken);

        Assert.Equal("1.7.0", found?.Version);
        Assert.Equal(UpdateState.Available, service.State);
    }

    [Fact]
    public async Task Skip_ThenANewerRelease_IsAnnounced()
    {
        service.Start();
        await WaitForAnnouncementsAsync(1);
        service.Skip();
        Assert.False(service.HasPending);

        updater.Next = Release("1.8.0");
        clock.Advance(UpdateService.CheckInterval);
        await WaitForAnnouncementsAsync(2);

        Assert.True(service.HasPending);
        Assert.Equal("1.8.0", Announced()[^1].Version);
    }

    [Fact]
    public async Task StopSkipping_MakesTheReleasePendingAgain()
    {
        settings.SetValue(UpdateSettings.SkippedVersion, "1.7.0");
        await service.CheckNowAsync(TestContext.Current.CancellationToken);
        Assert.False(service.HasPending);

        service.StopSkipping();

        Assert.True(service.HasPending);
    }

    [Fact]
    public async Task CheckNow_RemembersTheVersionSoTheToastStaysAway()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);

        service.Start();
        await WaitForChecksAsync(2);
        await DrainAsync();

        Assert.Empty(Announced());
    }

    [Fact]
    public async Task CheckNow_WhenUpToDate_ClearsTheRelease()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);
        updater.Next = null;

        var found = await service.CheckNowAsync(TestContext.Current.CancellationToken);

        Assert.Null(found);
        Assert.Equal(UpdateState.None, service.State);
        Assert.Null(service.Update);
    }

    [Fact]
    public async Task CheckNow_WhenTheFeedFails_Throws()
    {
        updater.CheckFailure = new UpdateCheckException("offline");

        await Assert.ThrowsAsync<UpdateCheckException>(() => service.CheckNowAsync(TestContext.Current.CancellationToken));

        Assert.Null(service.LastCheckedAt);
    }

    [Fact]
    public async Task Start_WhenTheBackgroundCheckFails_OnlyLogsAndTriesAgainWhenDue()
    {
        updater.CheckFailure = new UpdateCheckException("offline");
        service.Start();
        await WaitForChecksAsync(1);
        await DrainAsync();
        Assert.Equal(UpdateState.None, service.State);
        Assert.Empty(Announced());

        updater.CheckFailure = null;
        clock.Advance(UpdateService.Tick);
        await WaitForChecksAsync(2);
        await WaitForAnnouncementsAsync(1);
    }

    [Fact]
    public async Task StartDownload_Succeeds_BecomesReady()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);

        service.StartDownload();
        await WaitForStateAsync(UpdateState.Ready);

        Assert.Equal(["1.7.0"], updater.Downloads);
        Assert.Null(service.DownloadFailure);
        Assert.True(service.HasPending);
    }

    [Fact]
    public async Task StartDownload_ReportsPercentWhileDownloading()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);
        updater.HoldDownloads();

        service.StartDownload();
        await TestWait.UntilAsync(() => service.DownloadPercent == 40, () => $"percent {service.DownloadPercent}");

        Assert.Equal(UpdateState.Downloading, service.State);
        updater.ReleaseDownload();
        await WaitForStateAsync(UpdateState.Ready);
    }

    [Fact]
    public async Task CancelDownload_ReturnsToAvailableWithoutAFailure()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);
        updater.HoldDownloads();
        service.StartDownload();
        await TestWait.UntilAsync(() => updater.Downloads.Count == 1, () => "download not started");

        service.CancelDownload();
        await WaitForStateAsync(UpdateState.Available);

        Assert.Null(service.DownloadFailure);
    }

    [Theory]
    [InlineData(UpdateDownloadFailure.Verification)]
    [InlineData(UpdateDownloadFailure.DiskFull)]
    [InlineData(UpdateDownloadFailure.Network)]
    public async Task StartDownload_Fails_ReturnsToAvailableWithTheReasonAndRetryWorks(UpdateDownloadFailure failure)
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);
        updater.DownloadFailure = new UpdateDownloadException(failure, "failed");

        service.StartDownload();
        await WaitForStateAsync(UpdateState.Available);

        Assert.Equal(failure, service.DownloadFailure);

        // Retry: the same call starts a new download and clears the failure.
        updater.DownloadFailure = null;
        service.StartDownload();
        await WaitForStateAsync(UpdateState.Ready);

        Assert.Equal(2, updater.Downloads.Count);
        Assert.Null(service.DownloadFailure);
    }

    [Fact]
    public async Task StartDownload_WithAnUnexpectedError_DoesNotStayDownloading()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);
        updater.DownloadFailure = new InvalidDataException("corrupt package");

        service.StartDownload();
        await WaitForStateAsync(UpdateState.Available);

        Assert.Equal(UpdateDownloadFailure.Network, service.DownloadFailure);
    }

    [Fact]
    public async Task Channel_Changed_DropsAReleaseFoundOnTheOldChannelEvenWithChecksOff()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);
        service.Start();
        settings.SetValue(UpdateSettings.CheckAutomatically, false);
        updater.Next = null;

        settings.SetValue(UpdateSettings.Channel, UpdateChannel.Beta);

        Assert.Equal(UpdateState.None, service.State);
        Assert.Null(service.Update);
    }

    [Fact]
    public async Task StartDownload_WithAnIoError_ReportsNetworkFailure()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);
        updater.DownloadFailure = new IOException("cut");

        service.StartDownload();
        await WaitForStateAsync(UpdateState.Available);

        Assert.Equal(UpdateDownloadFailure.Network, service.DownloadFailure);
    }

    [Fact]
    public void StartDownload_WithNoReleaseFound_DoesNothing()
    {
        service.StartDownload();

        Assert.Empty(updater.Downloads);
        Assert.Equal(UpdateState.None, service.State);
    }

    [Fact]
    public async Task Tick_WhileDownloadedAndReady_DoesNotCheckOrReplaceTheRelease()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);
        service.StartDownload();
        await WaitForStateAsync(UpdateState.Ready);
        service.Start();
        await DrainAsync();
        var checks = updater.Checks.Count;

        updater.Next = Release("1.8.0");
        clock.Advance(UpdateService.CheckInterval);
        await DrainAsync();

        Assert.Equal(checks, updater.Checks.Count);
        Assert.Equal("1.7.0", service.Update?.Version);
    }

    [Fact]
    public void Start_WithAnUpdateLeftDownloadedByAnEarlierRun_IsReady()
    {
        updater.Downloaded = Release("1.7.0");

        service.Start();

        Assert.Equal(UpdateState.Ready, service.State);
        Assert.Equal("1.7.0", service.Update?.Version);
    }

    [Fact]
    public async Task RequestRestart_OnlyWhenReady()
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);
        Assert.False(service.RequestRestart());
        Assert.False(service.IsRestartRequested);

        service.StartDownload();
        await WaitForStateAsync(UpdateState.Ready);

        Assert.True(service.RequestRestart());
        Assert.True(service.IsRestartRequested);

        service.CancelRestart();
        Assert.False(service.IsRestartRequested);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApplyAfterExit_HandsTheUpdateToTheInstallerAndPassesTheRestartRequest(bool restart)
    {
        await service.CheckNowAsync(TestContext.Current.CancellationToken);
        service.StartDownload();
        await WaitForStateAsync(UpdateState.Ready);
        if (restart)
        {
            service.RequestRestart();
        }

        service.ApplyAfterExit();

        Assert.Equal([restart], updater.Applied);
        Assert.Equal("1.7.0", settings.Get(UpdateSettings.ApplyingVersion));
    }

    [Fact]
    public void ApplyAfterExit_WithNothingDownloaded_DoesNothing()
    {
        service.ApplyAfterExit();

        Assert.Empty(updater.Applied);
        Assert.Equal(string.Empty, settings.Get(UpdateSettings.ApplyingVersion));
    }

    [Fact]
    public void ApplyAfterExit_WhileAnotherCopyRuns_LeavesTheUpdateForTheLastCopyToQuit()
    {
        updater.Downloaded = Release("1.7.0");
        copies.AnotherRuns = true;

        service.ApplyAfterExit();

        // No marker either: the next start would say the update failed.
        Assert.Empty(updater.Applied);
        Assert.Equal(string.Empty, settings.Get(UpdateSettings.ApplyingVersion));

        copies.AnotherRuns = false;
        service.ApplyAfterExit();

        Assert.Equal([false], updater.Applied);
    }

    [Fact]
    public void ApplyAfterExit_WhenACopyStartedAfterRestartNow_DoesNotCloseIt()
    {
        updater.Downloaded = Release("1.7.0");
        service.Start();
        Assert.True(service.RequestRestart());
        copies.AnotherRuns = true;

        service.ApplyAfterExit();

        Assert.Empty(updater.Applied);
    }

    [Fact]
    public void ApplyAfterExit_WhenTheMarkerCannotBeWritten_StillApplies()
    {
        updater.Downloaded = Release("1.7.0");
        settings.WriteFailure = new IOException("disk");

        service.ApplyAfterExit();

        Assert.Equal([false], updater.Applied);
    }

    [Fact]
    public void ApplyAfterExit_WhenTheInstallerCannotBeStarted_DoesNotThrowOnTheWayOut()
    {
        updater.Downloaded = Release("1.7.0");
        updater.ApplyFailure = new InvalidOperationException("Update.exe is missing");

        service.ApplyAfterExit();

        Assert.Equal([false], updater.Applied);
    }

    [Fact]
    public void ApplyAfterExit_WhenTheBuildCannotUpdate_DoesNothing()
    {
        updater.Downloaded = Release("1.7.0");
        updater.CanUpdate = false;

        service.ApplyAfterExit();

        Assert.Empty(updater.Applied);
    }

    [Fact]
    public void TakeApplyFailure_WhenTheAppStillRunsTheOldVersion_ReportsOnce()
    {
        settings.SetValue(UpdateSettings.ApplyingVersion, "1.7.0");

        Assert.Equal("1.6.0", service.TakeApplyFailure());
        Assert.Null(service.TakeApplyFailure());
    }

    [Fact]
    public void TakeApplyFailure_WhenTheUpdateWasApplied_ReportsNothing()
    {
        settings.SetValue(UpdateSettings.ApplyingVersion, "1.6.0");

        Assert.Null(service.TakeApplyFailure());
        Assert.Equal(string.Empty, settings.Get(UpdateSettings.ApplyingVersion));
    }

    [Fact]
    public void TakeApplyFailure_WithNothingHandedOver_ReportsNothing() => Assert.Null(service.TakeApplyFailure());

    [Fact]
    public void TakeUpdatedTo_FirstStartAfterInstalling_SaysNothingAndRemembersTheVersion()
    {
        Assert.Null(service.TakeUpdatedTo());
        Assert.Equal("1.6.0", settings.Get(UpdateSettings.LastRunVersion));
        Assert.Null(service.TakeUpdatedTo());
    }

    [Fact]
    public void TakeUpdatedTo_AfterAnUpdate_ReportsTheNewVersionOnce()
    {
        settings.SetValue(UpdateSettings.LastRunVersion, "1.5.0");

        Assert.Equal("1.6.0", service.TakeUpdatedTo());
        Assert.Null(service.TakeUpdatedTo());
    }

    [Fact]
    public void TakeUpdatedTo_WhenTheBuildCannotUpdate_SaysNothing()
    {
        updater.CanUpdate = false;
        settings.SetValue(UpdateSettings.LastRunVersion, "1.5.0");

        Assert.Null(service.TakeUpdatedTo());
    }

    [Theory]
    [InlineData("1.7.0-beta.1", true)]
    [InlineData("1.7.0", false)]
    public void IsCurrentPrerelease_FollowsTheVersion(string version, bool expected)
    {
        updater.CurrentVersion = version;

        Assert.Equal(expected, service.IsCurrentPrerelease);
    }

    private static AvailableUpdate Release(string version)
        => new(version, Start, 1000, "notes", new Uri($"https://example.test/releases/{version}"));

    // The checks run on pool threads; a test waits for their effects, never sleeps.
    private async Task WaitForChecksAsync(int count)
        => await TestWait.UntilAsync(() => updater.Checks.Count >= count, () => $"{updater.Checks.Count} checks, expected {count}");

    private async Task WaitForAnnouncementsAsync(int count)
        => await TestWait.UntilAsync(() => Announced().Count >= count, () => $"{Announced().Count} announcements, expected {count}");

    private async Task WaitForStateAsync(UpdateState state)
        => await TestWait.UntilAsync(() => service.State == state, () => $"state {service.State}, expected {state}");

    // Lets background checks that were started run to their end: a cheap way to prove that none was started.
    private static Task DrainAsync() => Task.Run(() => { }, TestContext.Current.CancellationToken);

    private List<AvailableUpdate> Announced()
    {
        lock (announced)
        {
            return [.. announced];
        }
    }
}
