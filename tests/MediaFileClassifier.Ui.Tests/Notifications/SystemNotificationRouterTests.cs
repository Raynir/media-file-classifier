using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Notifications;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Tests.Notifications;

/// <summary>
/// Tests for what reaches the operating system, what the toasts still show, and what is taken back (E15-S03-T02).
/// </summary>
public sealed class SystemNotificationRouterTests
{
    private readonly InMemorySettingsStore settings = new();
    private readonly FakeSystemNotifications system = new();
    private readonly FakeAppPresence presence = new();
    private readonly FakeBrowserSession session = new();
    private readonly NotificationHistory history;
    private readonly NotificationService service;
    private readonly ToastHostViewModel toasts;

    public SystemNotificationRouterTests()
    {
        var clock = new ManualClock();
        history = new NotificationHistory(new InMemoryNotificationHistoryStore(), session, clock, NullLogger<NotificationHistory>.Instance);
        var router = new SystemNotificationRouter(system, presence, settings, session, history, action => action());
        service = new NotificationService(settings, action => action(), history, router);
        var commands = new CommandRegistry([], TestLocalizer.EnUs(), new FakeCapabilityGate());
        toasts = new ToastHostViewModel(service, commands, clock, new JobNotifications(new FakeJobProgress(), service, TestLocalizer.EnUs()), action => action());
    }

    private string Library => session.Current!.Layout.RootDirectory;

    [Fact]
    public void AResultInTheBackground_GoesToWindowsOnly_WithItsTexts()
    {
        presence.Set(AppPresenceState.InBackground);

        service.Notify(new Notification("Imported 3 files", NotificationSeverity.Success, new NotificationAction("Show", "a.show") { IsLasting = true })
        {
            Kept = true,
            Title = "Import finished",
            Details = "3 imported",
        });

        var shown = Assert.Single(system.Shown);
        Assert.Equal(("Import finished", "3 imported"), (shown.Title, shown.Details));
        Assert.Equal((Library, "browser-tests"), (shown.LibraryDirectory, shown.LibraryName));
        Assert.Equal(["Show"], shown.Buttons);
        Assert.True(shown.IsSilent);
        Assert.Equal(Assert.Single(history.Entries).Id, shown.EntryId);
        Assert.Empty(toasts.Toasts);
    }

    [Fact]
    public void AProblem_AlsoStaysAsAToast_AndMakesASound_WithoutButtonsThatEndWithTheApp()
    {
        presence.Set(AppPresenceState.Hidden);

        service.Notify(new Notification("Couldn't back up", NotificationSeverity.Error, new NotificationAction("Try again", () => Task.CompletedTask))
        {
            SecondAction = new NotificationAction("Log", "a.log") { IsLasting = true },
        });

        var shown = Assert.Single(system.Shown);
        Assert.Equal(("Couldn't back up", null), (shown.Title, shown.Details));
        Assert.False(shown.IsSilent);
        Assert.Equal(["Log"], shown.Buttons);
        Assert.Single(toasts.Toasts);
    }

    [Theory]
    [InlineData(true, false, SystemNotificationAvailability.Available)]
    [InlineData(false, true, SystemNotificationAvailability.Available)]
    [InlineData(false, false, SystemNotificationAvailability.NotInstalled)]
    [InlineData(false, false, SystemNotificationAvailability.TurnedOffInSystem)]
    public void WhenWindowsDoesNotShowIt_AToastDoes(bool refuses, bool settingOff, SystemNotificationAvailability availability)
    {
        system.Refuses = refuses;
        system.Availability = availability;
        settings.SetValue(KnownSettings.WindowsNotifications, !settingOff);
        presence.Set(AppPresenceState.InBackground);

        service.Notify(Result("Import finished"));

        Assert.Empty(system.Shown);
        Assert.Single(toasts.Toasts);
    }

    [Fact]
    public void WithInformationalNotificationsOff_AResultDoesNotReachWindows()
    {
        settings.SetValue(KnownSettings.InformationalNotifications, false);
        presence.Set(AppPresenceState.InBackground);

        service.Notify(Result("Import finished"));

        Assert.Empty(system.Shown);
        Assert.Single(history.Entries);
    }

    [Fact]
    public void AResultInWindows_ReplacesTheToastWithTheSameKey()
    {
        service.Notify(new Notification("Backup failed", NotificationSeverity.Warning, Key: "backup"));
        presence.Set(AppPresenceState.InBackground);

        service.Notify(Result("Backup finished", "backup"));

        Assert.Empty(toasts.Toasts);
        Assert.Equal("Backup finished", Assert.Single(system.Shown).Title);
    }

    [Fact]
    public void ShortWorkInTheApp_TakesBackWhatWindowsSaidWithTheSameKey()
    {
        presence.Set(AppPresenceState.InBackground);
        service.Notify(new Notification("Backup failed", NotificationSeverity.Warning, Key: "backup"));

        service.Notify(Result("Backup finished", "backup") with { Duration = TimeSpan.FromSeconds(2) });

        Assert.Empty(system.Shown);
        Assert.Equal("Backup finished", Assert.Single(toasts.Toasts).Notification.Message);
    }

    [Fact]
    public void ComingToTheFront_ClearsTheLibraryAndTheApp_OnceUntilSomethingIsSent()
    {
        presence.Set(AppPresenceState.InFront);
        Assert.Equal([Library, null], system.Cleared);

        presence.Set(AppPresenceState.InBackground);
        presence.Set(AppPresenceState.InFront);
        Assert.Equal(2, system.Cleared.Count);

        presence.Set(AppPresenceState.InBackground);
        service.Notify(Result("Import finished"));
        presence.Set(AppPresenceState.InFront);

        Assert.Empty(system.Shown);
        Assert.Equal([Library, null, Library], system.Cleared);
    }

    [Fact]
    public async Task OpeningALibraryInFront_ClearsWhatAnEarlierRunLeft_ButNotInTheBackground()
    {
        var library = session.Current;
        await session.SetCurrentAsync(null);
        presence.Set(AppPresenceState.InBackground);
        system.Cleared.Clear();

        await session.SetCurrentAsync(library);
        Assert.Empty(system.Cleared);

        presence.Set(AppPresenceState.InFront);
        Assert.Contains(Library, system.Cleared);
    }

    [Fact]
    public void OneThatIsReadOrTakenBack_LeavesWindows()
    {
        presence.Set(AppPresenceState.InBackground);
        service.Notify(Result("a"));
        service.Notify(Result("b", "key"));

        history.MarkRead(history.Entries.Single(entry => entry.Message == "a").Id);
        Assert.Equal("b", Assert.Single(system.Shown).Title);

        service.Dismiss("key");
        Assert.Empty(system.Shown);
    }

    [Theory]
    [InlineData(AppPresenceState.InFront, 0, 0)]
    [InlineData(AppPresenceState.InBackground, 1, 1)]
    public void AResultItsDialogShows_IsSeenOnlyInFront(AppPresenceState state, int inWindows, int unread)
    {
        presence.Set(state);

        service.Notify(Result("Backup finished") with { IsSeen = true });

        Assert.Equal(inWindows, system.Shown.Count);
        Assert.Equal(unread, history.UnreadCount);
        Assert.Single(history.Entries);
        Assert.Empty(toasts.Toasts);
    }

    private static Notification Result(string message, string? key = null) => new(message, NotificationSeverity.Success, Key: key) { Kept = true };
}
