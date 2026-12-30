using MediaFileClassifier.Infrastructure.Abstractions.Updates;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.Updates;
using MediaFileClassifier.Ui.Updates;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Ui.Tests.Updates;

/// <summary>
/// Tests for which of the update messages of <see cref="UpdatePresenter"/> the notification history keeps (D1345).
/// </summary>
public sealed class UpdatePresenterTests : IDisposable
{
    private readonly FakeAppUpdater updater = new();
    private readonly InMemorySettingsStore settings = new();
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero));
    private readonly RecordingNotifications notifications = new();
    private readonly UpdateService service;
    private readonly UpdatePresenter presenter;

    public UpdatePresenterTests()
    {
        service = new UpdateService(updater, settings, clock);
        presenter = new UpdatePresenter(service, notifications, TestLocalizer.EnUs());
    }

    public void Dispose() => service.Dispose();

    [Fact]
    public async Task TheNewsOfARelease_IsKeptForTheApp()
    {
        updater.Next = new AvailableUpdate("1.7.0", null, 4_000_000, "- fixed it", new Uri("https://example.test/r"));

        await presenter.StartAfterAsync(Task.CompletedTask);
        await TestWait.UntilAsync(() => notifications.Sent.Count > 0, () => "no announcement");

        AssertKeptForTheApp(Assert.Single(notifications.Sent));
    }

    [Fact]
    public async Task TheFirstStartAfterAnUpdate_IsKeptForTheApp()
    {
        settings.SetValue(UpdateSettings.LastRunVersion, "1.5.0");

        await presenter.StartAfterAsync(Task.CompletedTask);

        AssertKeptForTheApp(Assert.Single(notifications.Sent));
    }

    [Fact]
    public async Task AnUpdateThatWasNotApplied_IsKeptForTheApp()
    {
        settings.SetValue(UpdateSettings.ApplyingVersion, "1.7.0");

        await presenter.StartAfterAsync(Task.CompletedTask);

        AssertKeptForTheApp(Assert.Single(notifications.Sent));
    }

    private static void AssertKeptForTheApp(Notification notification)
    {
        Assert.True(notification.IsKept);
        Assert.True(notification.IsAboutApp);
        Assert.True(Assert.IsType<NotificationAction>(notification.Action).CanBeSaved);
    }
}
