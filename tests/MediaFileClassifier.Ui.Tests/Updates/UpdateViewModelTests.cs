using MediaFileClassifier.Infrastructure.Abstractions.Updates;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.Updates;
using MediaFileClassifier.Ui.Updates;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Ui.Tests.Updates;

public sealed class UpdateViewModelTests : IDisposable
{
    private readonly FakeAppUpdater updater = new() { Next = new AvailableUpdate("1.7.0", null, 4_000_000, "- fixed it", new Uri("https://example.test/r")) };
    private readonly InMemorySettingsStore settings = new();
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero));
    private readonly CountingJobs jobs = new();
    private readonly RecordingExit exit = new();
    private readonly FakeRunningAppCopies copies = new();
    private readonly UpdateService service;
    private readonly UpdateRestart restart;
    private readonly UpdateViewModel card;

    public UpdateViewModelTests()
    {
        service = new UpdateService(updater, settings, clock, copies);
        restart = new UpdateRestart(service, () => exit, new RecordingNotifications(), TestLocalizer.EnUs(), clock, action => action(), jobs);
        card = new UpdateViewModel(service, restart, settings, TestLocalizer.EnUs(), post: action => action());
    }

    public void Dispose()
    {
        card.Dispose();
        restart.Dispose();
        service.Dispose();
    }

    [Fact]
    public async Task Check_FindsARelease_ShowsItWithItsNotes()
    {
        await card.CheckAsync();

        Assert.True(card.IsOpen);
        Assert.Equal(UpdatePage.Available, card.Page);
        Assert.True(card.ShowsNotes);
        Assert.Equal("- fixed it", card.Notes);
        Assert.Contains("1.7.0", card.MetaText, StringComparison.Ordinal);
        Assert.False(card.IsBeta);
    }

    [Fact]
    public async Task Check_WhenUpToDate_ShowsTheUpToDatePage()
    {
        updater.Next = null;

        await card.CheckAsync();

        Assert.Equal(UpdatePage.UpToDate, card.Page);
        Assert.Contains("1.6.0", card.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_WhenTheFeedFails_ShowsTheFailureAndRetryChecksAgain()
    {
        updater.CheckFailure = new UpdateCheckException("offline");

        await card.CheckAsync();

        Assert.Equal(UpdatePage.CheckFailed, card.Page);
        Assert.Equal("offline", card.ErrorDetail);

        updater.CheckFailure = null;
        await card.RetryCommand.ExecuteAsync(null);

        Assert.Equal(UpdatePage.Available, card.Page);
        Assert.Equal(2, updater.Checks.Count);
    }

    [Fact]
    public async Task Check_WhenTheSettingsFileCannotBeWritten_ShowsTheFailureInsteadOfCrashing()
    {
        settings.WriteFailure = new IOException("locked");

        await card.CheckAsync();

        Assert.Equal(UpdatePage.CheckFailed, card.Page);
    }

    [Fact]
    public async Task Show_WhenNothingIsKnown_ChecksFirst()
    {
        await card.ShowAsync();

        Assert.Equal(UpdatePage.Available, card.Page);
        Assert.Single(updater.Checks);
    }

    [Fact]
    public async Task Download_ShowsProgressThenReady()
    {
        await card.CheckAsync();
        updater.HoldDownloads();

        card.DownloadCommand.Execute(null);
        await TestWait.UntilAsync(() => card.Percent == 40, () => $"percent {card.Percent}");

        Assert.Equal(UpdatePage.Downloading, card.Page);
        Assert.True(card.IsDownloading);

        updater.ReleaseDownload();
        await TestWait.UntilAsync(() => card.Page == UpdatePage.Ready, () => $"page {card.Page}");

        Assert.True(card.IsReady);
        Assert.Contains("1.7.0", card.ReadyText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancel_WhileDownloading_GoesBackToAvailable()
    {
        await card.CheckAsync();
        updater.HoldDownloads();
        card.DownloadCommand.Execute(null);
        await TestWait.UntilAsync(() => updater.Downloads.Count == 1, () => "download not started");

        card.CancelCommand.Execute(null);
        await TestWait.UntilAsync(() => card.Page == UpdatePage.Available, () => $"page {card.Page}");

        Assert.Equal(UpdateState.Available, service.State);
    }

    [Theory]
    [InlineData(UpdateDownloadFailure.Verification, true)]
    [InlineData(UpdateDownloadFailure.Network, false)]
    [InlineData(UpdateDownloadFailure.DiskFull, false)]
    public async Task Download_Fails_ShowsTheReasonAndRetryDownloadsAgain(UpdateDownloadFailure failure, bool verification)
    {
        await card.CheckAsync();
        updater.DownloadFailure = new UpdateDownloadException(failure, "failed");

        card.DownloadCommand.Execute(null);
        await TestWait.UntilAsync(() => card.Page == UpdatePage.DownloadFailed, () => $"page {card.Page}");

        Assert.Equal(verification, card.IsVerifyFailure);
        Assert.Equal(verification, card.DownloadErrorReason.Length == 0);

        updater.DownloadFailure = null;
        await card.RetryCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => card.Page == UpdatePage.Ready, () => $"page {card.Page}");

        Assert.Equal(2, updater.Downloads.Count);
    }

    [Fact]
    public async Task Skip_ClosesTheCardAndMarksTheReleaseSkipped()
    {
        await card.CheckAsync();

        card.SkipCommand.Execute(null);

        Assert.False(card.IsOpen);
        Assert.True(card.IsSkipped);
        Assert.False(service.HasPending);
    }

    [Fact]
    public async Task RestartNow_WithNoJobs_QuitsForTheUpdate()
    {
        await MakeReadyAsync();

        await card.RestartNowCommand.ExecuteAsync(null);

        Assert.Equal(1, exit.Exits);
        Assert.True(service.IsRestartRequested);
    }

    [Fact]
    public async Task RestartNow_WhileAnotherCopyRuns_ClosesTheCardSoThatTheReasonIsSeen()
    {
        await MakeReadyAsync();
        await card.ShowAsync();
        Assert.True(card.IsOpen);
        copies.AnotherRuns = true;

        await card.RestartNowCommand.ExecuteAsync(null);

        Assert.False(card.IsOpen);
        Assert.Equal(0, exit.Exits);
        Assert.Equal(UpdateState.Ready, service.State);
    }

    [Fact]
    public async Task RestartNow_WithJobs_AsksHowToGoOn()
    {
        await MakeReadyAsync();
        jobs.Pending = 1;

        await card.RestartNowCommand.ExecuteAsync(null);

        Assert.Equal(UpdatePage.Jobs, card.Page);
        Assert.Equal(0, exit.Exits);
        Assert.Contains("1", card.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Jobs_Cancel_GoesBackToReady()
    {
        await MakeReadyAsync();
        card.ShowJobs(2);

        card.CancelCommand.Execute(null);

        Assert.Equal(UpdatePage.Ready, card.Page);
        Assert.True(card.IsOpen);
    }

    [Fact]
    public async Task Jobs_WaitForJobs_ClosesTheCardAndKeepsTheServiceWaiting()
    {
        await MakeReadyAsync();
        jobs.Pending = 2;
        card.ShowJobs(2);

        card.WaitForJobsCommand.Execute(null);

        Assert.False(card.IsOpen);
        Assert.True(service.IsWaitingForJobs);
        Assert.Equal(0, exit.Exits);
    }

    [Fact]
    public async Task Jobs_PauseAndRestart_QuitsAtOnceWithJobsRunning()
    {
        await MakeReadyAsync();
        jobs.Pending = 2;
        card.ShowJobs(2);

        await card.PauseAndRestartCommand.ExecuteAsync(null);

        Assert.False(card.IsOpen);
        Assert.Equal(1, exit.Exits);
    }

    [Fact]
    public async Task ReadyPage_ToggleNotes_ShowsAndHidesTheNotes()
    {
        await MakeReadyAsync();
        Assert.False(card.ShowsNotes);

        card.ToggleNotesCommand.Execute(null);
        Assert.True(card.ShowsNotes);

        card.ToggleNotesCommand.Execute(null);
        Assert.False(card.ShowsNotes);
    }

    [Fact]
    public void ShowWhatsNew_ShowsTheNotesOfTheRunningVersion()
    {
        updater.ReleaseNotes = "## 1.6.0\n- new things";

        card.ShowWhatsNew("1.6.0");

        Assert.Equal(UpdatePage.WhatsNew, card.Page);
        Assert.True(card.IsOpen);
        Assert.True(card.HasNotes);
        Assert.Equal("## 1.6.0\n- new things", card.Notes);
        Assert.Contains("1.6.0", card.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void ShowWhatsNew_WithoutNotes_HasNoNotes()
    {
        card.ShowWhatsNew("1.6.0");

        Assert.False(card.HasNotes);
    }

    private async Task MakeReadyAsync()
    {
        await card.CheckAsync();

        // The service sets Ready before it raises Changed, so waiting for the state alone races the card following it on
        // the download's thread (MFC-1167). This handler runs after the card's, which subscribed first.
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Changed += (_, _) =>
        {
            if (service.State == UpdateState.Ready)
            {
                ready.TrySetResult();
            }
        };
        card.DownloadCommand.Execute(null);
        await ready.Task.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), TestContext.Current.CancellationToken);
        await card.ShowAsync();
    }
}
