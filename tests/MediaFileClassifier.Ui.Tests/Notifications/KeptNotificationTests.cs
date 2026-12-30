using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Notifications;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Tests.Notifications;

/// <summary>
/// Tests for what the notification service and the toasts tell the history (E15-S02-T01, D1345, D1347).
/// </summary>
public sealed class KeptNotificationTests
{
    private readonly InMemorySettingsStore settings = new();
    private readonly ManualClock clock = new();
    private readonly NotificationHistory history;
    private readonly NotificationService service;
    private readonly ToastHostViewModel host;

    public KeptNotificationTests()
    {
        history = new NotificationHistory(new InMemoryNotificationHistoryStore(), new FakeBrowserSession(open: false), clock, NullLogger<NotificationHistory>.Instance);
        service = new NotificationService(settings, action => action(), history);
        var commands = new CommandRegistry([], TestLocalizer.EnUs(), new FakeCapabilityGate());
        var jobs = new JobNotifications(new FakeJobProgress(), service, TestLocalizer.EnUs());
        host = new ToastHostViewModel(service, commands, clock, jobs, action => action());
    }

    [Theory]
    [InlineData(NotificationSeverity.Info, null, false)]
    [InlineData(NotificationSeverity.Success, null, false)]
    [InlineData(NotificationSeverity.Warning, null, true)]
    [InlineData(NotificationSeverity.Error, null, true)]
    [InlineData(NotificationSeverity.Success, true, true)]
    [InlineData(NotificationSeverity.Warning, false, false)]
    public void OnlyKeptNotifications_GoIntoTheHistory_AndAllMakeAToast(NotificationSeverity severity, bool? kept, bool expected)
    {
        service.Notify(new Notification("a", severity) { Kept = kept });

        Assert.Equal(expected ? 1 : 0, history.UnreadCount);
        Assert.Equal(expected, Assert.Single(host.Toasts).Notification.Entry is not null);
    }

    [Fact]
    public void WithInformationalNotificationsOff_AResultMakesNoToast_ButIsKept()
    {
        settings.SetValue(KnownSettings.InformationalNotifications, false);

        service.Notify(new Notification("Import finished", NotificationSeverity.Success) { Kept = true });
        service.Info("Search saved");

        Assert.Empty(host.Toasts);
        Assert.Equal("Import finished", Assert.Single(history.Entries).Message);
        Assert.Equal(1, history.UnreadCount);
    }

    [Fact]
    public void AToastThatGoesAwayByItself_StaysUnread()
    {
        service.Notify(new Notification("Import finished", NotificationSeverity.Success) { Kept = true });

        clock.Advance(ToastViewModel.AutoDismissAfter);

        Assert.Empty(host.Toasts);
        Assert.Equal(1, history.UnreadCount);
    }

    [Theory]
    [InlineData(NotificationSeverity.Success)]
    [InlineData(NotificationSeverity.Error)]
    public void ClosingTheToast_MarksOnlyItRead(NotificationSeverity severity)
    {
        service.Notify(new Notification("a", severity) { Kept = true });
        service.Error("another");

        host.Toasts[0].DismissCommand.Execute(null);

        Assert.Equal("a", Assert.Single(history.Entries, entry => entry.IsRead).Message);
        Assert.Equal(1, history.UnreadCount);
    }

    [Fact]
    public async Task UsingAButton_MarksItReadBeforeTheActionRuns()
    {
        var unreadThen = -1;
        service.Notify(new Notification("a", NotificationSeverity.Error, new NotificationAction("Try again", () => Task.CompletedTask))
        {
            SecondAction = new NotificationAction("Undo", () =>
            {
                unreadThen = history.UnreadCount;
                return Task.CompletedTask;
            }),
        });

        await host.Toasts[0].RunSecondActionAsync();

        Assert.Equal(0, unreadThen);
        Assert.Empty(host.Toasts);
    }

    [Fact]
    public void AToastDroppedForRoom_StaysUnread()
    {
        service.Notify(new Notification("first", NotificationSeverity.Success) { Kept = true });
        for (var number = 0; number < ToastHostViewModel.MaxVisible; number++)
        {
            service.Error($"error {number}");
        }

        Assert.DoesNotContain(host.Toasts, toast => toast.Message == "first");
        Assert.Equal(1 + ToastHostViewModel.MaxVisible, history.UnreadCount);
    }

    [Theory]
    [InlineData(NotificationSeverity.Success)]
    [InlineData(NotificationSeverity.Error)]
    public void AResultSeenInItsDialog_IsKeptAsRead_WithoutAToast(NotificationSeverity severity)
    {
        service.Notify(new Notification("Exported", severity, AlwaysShow: true) { Kept = true, IsSeen = true });

        Assert.Empty(host.Toasts);
        Assert.True(Assert.Single(history.Entries).IsRead);
        Assert.Equal(0, history.UnreadCount);
    }

    [Fact]
    public void Dismiss_TakesTheToastBack_AndLeavesTheEntryUnreadWithOnlyItsLastingButton()
    {
        service.Notify(new Notification("a", NotificationSeverity.Warning, new NotificationAction("Resume", "x.resume"), "key")
        {
            SecondAction = NotificationAction.ShowFile("Show in folder", "backup.zip"),
        });
        Assert.Equal(2, Assert.Single(history.Entries).Actions.Count);

        service.Dismiss("key");

        Assert.Empty(host.Toasts);
        var entry = Assert.Single(history.Entries);
        Assert.False(entry.IsRead);
        Assert.Equal("Show in folder", Assert.Single(entry.Actions).Label);
    }

    [Fact]
    public void ANotificationThatIsNotKept_LeavesAnEarlierEntryWithItsKey()
    {
        service.Notify(new Notification("Couldn't save the search", NotificationSeverity.Warning, Key: "search"));
        service.Notify(new Notification("Search saved", NotificationSeverity.Success, Key: "search"));

        Assert.Equal("Search saved", Assert.Single(host.Toasts).Message);
        Assert.Equal("Couldn't save the search", Assert.Single(history.Entries).Message);
        Assert.Equal(1, history.UnreadCount);
    }
}
