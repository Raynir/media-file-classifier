using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Notifications;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Notifications;

/// <summary>
/// Tests for the row "Show Windows notifications" in the settings (E15-S03-T02, D1352, D1353).
/// </summary>
public sealed class WindowsNotificationsStatusTests : IAsyncDisposable
{
    private readonly FakeSystemNotifications system = new();
    private readonly FakeAppPresence presence = new();
    private readonly Links links = new();
    private readonly TestServices app;

    public WindowsNotificationsStatusTests() => app = TestServices.Build(configure: services =>
    {
        services.AddSingleton<ISystemNotifications>(system);
        services.AddSingleton<IAppPresence>(presence);
        services.AddSingleton<ILinkLauncher>(links);
    });

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public Task TheRow_SaysWhyWindowsShowsNothing_AndLooksAgainWhenTheAppComesToTheFront() => TestApp.RunAsync(async () =>
    {
        system.Availability = SystemNotificationAvailability.NotInstalled;
        var row = app.Services.GetRequiredService<SettingsViewModel>().Categories
            .SelectMany(category => category.Entries)
            .OfType<BooleanSettingItemViewModel>()
            .Single(item => item.Definition == KnownSettings.WindowsNotifications);
        Assert.True(row.Value);
        Assert.False(row.IsEditable);
        Assert.Equal("Windows notifications work only in the installed app.", row.StatusText);
        Assert.Null(row.StatusLink);

        system.Availability = SystemNotificationAvailability.TurnedOffInSystem;
        presence.Set(AppPresenceState.InFront);
        Assert.True(row.IsEditable);
        Assert.Equal("They are turned off in Windows.", row.StatusText);
        Assert.Equal("Open Windows settings", row.StatusLink);
        await row.OpenStatusLinkCommand.ExecuteAsync(null);
        Assert.Equal("ms-settings:notifications", links.Opened?.ToString());

        system.Availability = SystemNotificationAvailability.Available;
        presence.Set(AppPresenceState.InFront);
        Assert.Null(row.StatusText);
        Assert.Null(row.StatusLink);
    });

    [Fact]
    public void APlatformWithoutTheService_ShowsNothingAndSaysNotInstalled()
    {
        var none = new NoSystemNotifications();

        Assert.False(none.Show(new SystemNotification("a", "b")));
        Assert.Equal(SystemNotificationAvailability.NotInstalled, none.Availability);
        Assert.Null(none.StartupClick);
    }

    private sealed class Links : ILinkLauncher
    {
        public Uri? Opened { get; private set; }

        public Task<bool> OpenAsync(Uri address)
        {
            Opened = address;
            return Task.FromResult(true);
        }
    }
}
