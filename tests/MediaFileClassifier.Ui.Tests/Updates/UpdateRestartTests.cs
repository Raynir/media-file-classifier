using MediaFileClassifier.Infrastructure.Abstractions.Updates;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.Updates;
using MediaFileClassifier.Ui.Updates;
using MediaFileClassifier.UseCases.Models.DownloadModel;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Ui.Tests.Updates;

public sealed class UpdateRestartTests : IDisposable
{
    private readonly FakeAppUpdater updater = new() { Downloaded = new AvailableUpdate("1.7.0", null, 1, null, new Uri("https://example.test/r")) };
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero));
    private readonly CountingJobs jobs = new();
    private readonly RecordingExit exit = new();
    private readonly RecordingNotifications notifications = new();
    private readonly ModelDownloadActivity downloads = new();
    private readonly FakeRunningAppCopies copies = new();
    private readonly UpdateService service;
    private readonly UpdateRestart restart;

    public UpdateRestartTests()
    {
        service = new UpdateService(updater, new InMemorySettingsStore(), clock, copies);

        // The update is downloaded already: Start() finds it Ready and checks nothing.
        service.Start();
        restart = new UpdateRestart(service, () => exit, notifications, TestLocalizer.EnUs(), clock, action => action(), jobs, downloads);
    }

    public void Dispose()
    {
        restart.Dispose();
        service.Dispose();
    }

    [Fact]
    public async Task TryRestartNow_WithNoJobs_QuitsAndAsksForTheRestart()
    {
        var running = await restart.TryRestartNowAsync();

        Assert.Equal(0, running);
        Assert.Equal(1, exit.Exits);
        Assert.True(service.IsRestartRequested);
    }

    [Fact]
    public async Task TryRestartNow_WithJobs_ReturnsTheCountAndDoesNotQuit()
    {
        jobs.Pending = 3;

        var running = await restart.TryRestartNowAsync();

        Assert.Equal(3, running);
        Assert.Equal(0, exit.Exits);
        Assert.False(service.IsRestartRequested);
    }

    [Fact]
    public async Task CountRunning_AddsModelDownloadsToThePendingJobs()
    {
        jobs.Pending = 2;
        using var download = downloads.Begin();

        Assert.Equal(3, await restart.CountRunningAsync());
    }

    [Fact]
    public async Task TryRestartNow_WithOnlyAModelDownload_DoesNotQuit()
    {
        using var download = downloads.Begin();

        Assert.Equal(1, await restart.TryRestartNowAsync());
        Assert.Equal(0, exit.Exits);
    }

    [Fact]
    public async Task Restart_PauseJobsPath_QuitsEvenWithJobsRunning()
    {
        jobs.Pending = 5;

        await restart.RestartAsync();

        Assert.Equal(1, exit.Exits);
        Assert.True(service.IsRestartRequested);
    }

    [Fact]
    public async Task Restart_WhenTheExitIsRefused_CancelsTheRestartAndKeepsTheUpdateReady()
    {
        exit.Quits = false;

        await restart.RestartAsync();

        Assert.False(service.IsRestartRequested);
        Assert.Equal(UpdateState.Ready, service.State);
    }

    [Fact]
    public async Task Restart_WhenTheExitThrows_CancelsTheRestart()
    {
        exit.Failure = new InvalidOperationException("closing");

        await restart.RestartAsync();

        Assert.False(service.IsRestartRequested);
    }

    [Fact]
    public async Task Restart_WhileAnotherCopyRuns_StaysOpenAndSaysWhy_UntilThatCopyQuits()
    {
        copies.AnotherRuns = true;

        await restart.TryRestartNowAsync();

        Assert.Equal(0, exit.Exits);
        Assert.False(service.IsRestartRequested);
        Assert.Equal(UpdateState.Ready, service.State);
        Assert.StartsWith("Another copy of Media File Classifier is running", Assert.Single(notifications.Sent).Message, StringComparison.Ordinal);

        copies.AnotherRuns = false;
        await restart.TryRestartNowAsync();

        Assert.Equal(1, exit.Exits);
        Assert.True(service.IsRestartRequested);
    }

    [Fact]
    public async Task Restart_WhenNoUpdateIsReady_DoesNotQuit()
    {
        updater.Downloaded = null;
        using var other = new UpdateService(new FakeAppUpdater(), new InMemorySettingsStore(), clock);
        using var idle = new UpdateRestart(other, () => exit, notifications, TestLocalizer.EnUs(), clock, action => action(), jobs);

        await idle.RestartAsync();

        Assert.Equal(0, exit.Exits);
    }

    [Fact]
    public void WaitForJobs_WhileJobsRun_ShowsNoCountdown()
    {
        jobs.Pending = 1;

        restart.WaitForJobs();
        clock.Advance(0);
        clock.Advance(UpdateRestart.JobPoll * 3);

        Assert.True(service.IsWaitingForJobs);
        Assert.False(restart.IsCountingDown);
        Assert.Empty(notifications.Sent);
    }

    [Fact]
    public void WaitForJobs_WhenTheJobsEnd_ShowsTheStickyCountdownThatRestartsAfterSixtySeconds()
    {
        jobs.Pending = 1;
        restart.WaitForJobs();
        clock.Advance(0);
        jobs.Pending = 0;

        clock.Advance(UpdateRestart.JobPoll);

        var toast = Assert.Single(notifications.Sent);
        Assert.True(toast.Sticky);
        Assert.True(toast.AlwaysShow);
        Assert.Equal(UpdateCommands.RestartNow, toast.Action?.CommandId);
        Assert.True(restart.IsCountingDown);
        Assert.Equal(0, exit.Exits);

        clock.Advance(UpdateRestart.Countdown - TimeSpan.FromSeconds(1));
        Assert.Equal(0, exit.Exits);
        Assert.Equal("Restarting to update in 1 s", toast.LiveMessage?.Value);

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(1, exit.Exits);
        Assert.True(service.IsRestartRequested);
    }

    [Fact]
    public void WaitForJobs_WhenJobsStartDuringTheCountdown_WaitsForThemInsteadOfRestarting()
    {
        restart.WaitForJobs();
        clock.Advance(0);
        Assert.True(restart.IsCountingDown);

        jobs.Pending = 2;
        clock.Advance(UpdateRestart.Countdown);

        Assert.Equal(0, exit.Exits);
        Assert.False(restart.IsCountingDown);
        Assert.True(service.IsWaitingForJobs);

        jobs.Pending = 0;
        clock.Advance(UpdateRestart.JobPoll);

        Assert.True(restart.IsCountingDown);
    }

    [Fact]
    public void WaitForJobs_WhenAnotherCopyRunsAtTheEndOfTheCountdown_ReplacesTheCountdownWithTheReason()
    {
        restart.WaitForJobs();
        clock.Advance(0);
        copies.AnotherRuns = true;

        clock.Advance(UpdateRestart.Countdown);

        Assert.Equal(0, exit.Exits);
        Assert.False(service.IsWaitingForJobs);
        Assert.Equal(2, notifications.Sent.Count);
        Assert.NotNull(notifications.Sent[0].Key);
        Assert.Equal(notifications.Sent[0].Key, notifications.Sent[1].Key);
    }

    [Fact]
    public void WaitForJobs_ClosingTheCountdownToast_CancelsTheRestart()
    {
        restart.WaitForJobs();
        clock.Advance(0);
        var toast = Assert.Single(notifications.Sent);

        toast.Closed?.Invoke();
        clock.Advance(UpdateRestart.Countdown * 2);

        Assert.False(restart.IsCountingDown);
        Assert.False(service.IsWaitingForJobs);
        Assert.Equal(0, exit.Exits);
        Assert.Equal(UpdateState.Ready, service.State);
    }

    [Fact]
    public void WaitForJobs_CalledTwice_ShowsOneCountdown()
    {
        restart.WaitForJobs();
        restart.WaitForJobs();
        clock.Advance(0);
        restart.WaitForJobs();

        Assert.Single(notifications.Sent);
    }

    [Fact]
    public void WaitForJobs_WhenCountingFails_AsksAgainAtTheNextPoll()
    {
        jobs.Failure = new InvalidOperationException("library closing");
        restart.WaitForJobs();
        clock.Advance(0);
        Assert.Empty(notifications.Sent);

        jobs.Failure = null;
        clock.Advance(UpdateRestart.JobPoll);

        Assert.Single(notifications.Sent);
    }

    [Fact]
    public void StopWaiting_EndsTheWait()
    {
        jobs.Pending = 1;
        restart.WaitForJobs();
        clock.Advance(0);

        restart.StopWaiting();
        jobs.Pending = 0;
        clock.Advance(UpdateRestart.JobPoll * 2);

        Assert.False(service.IsWaitingForJobs);
        Assert.Empty(notifications.Sent);
    }
}
