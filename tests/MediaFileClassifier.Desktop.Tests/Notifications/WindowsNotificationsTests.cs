using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using MediaFileClassifier.Desktop.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Paths;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Desktop.Tests.Notifications;

/// <summary>
/// Tests for the Windows notifications without sending any: a copy that isn't installed, and a click that arrives.
/// </summary>
public sealed class WindowsNotificationsTests
{
    private static readonly NotificationLaunch Launch = new(Guid.NewGuid(), @"D:\Library", 0, Data: null);

    [Fact]
    public async Task NotInstalled_ShowsNothing_AndSaysSo()
    {
        using var notifications = Create(new NotificationStart(null, null, []));

        await notifications.RegisterAsync();

        Assert.Equal(SystemNotificationAvailability.NotInstalled, notifications.Availability);
        Assert.False(notifications.Show(new SystemNotification("a", "A")));
        notifications.Remove("a", null);
        notifications.RemoveAll(@"D:\Library");
        Assert.Null(notifications.StartupClick);
    }

    [Fact]
    public void StartupClick_IsKept()
    {
        using var notifications = Create(new NotificationStart(null, Launch, []));

        Assert.Equal(Launch.ToClick(), notifications.StartupClick);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Request_IsAnsweredOnlyWhenTheClickIsTaken(bool isTaken)
    {
        using var notifications = Create(new NotificationStart(null, null, []));
        var offered = new List<(SystemNotificationClick Click, bool OnlyIfLibraryIsOpen)>();
        notifications.Clicked += (_, args) =>
        {
            offered.Add((args.Click, args.OnlyIfLibraryIsOpen));
            args.Handled = isTaken;
        };

        var here = new OpenNotificationHereRequest(notifications).Handle(Launch.ToString());
        var any = new OpenNotificationRequest(notifications).Handle(Launch.ToString());

        Assert.Equal((isTaken, isTaken), (here is not null, any is not null));
        Assert.Equal([(Launch.ToClick(), true), (Launch.ToClick(), false)], offered);
    }

    [Fact]
    public void ComClass_PassesTheClickedText()
    {
        // As Windows calls it: through COM pointers, not .NET objects.
        string? clicked = null;
        var wrappers = new StrategyBasedComWrappers();
        var unknown = wrappers.GetOrCreateComInterfaceForObject(new NotificationActivator.Factory(text => clicked = text), CreateComInterfaceFlags.None);
        var factory = (IClassFactory)wrappers.GetOrCreateObjectForComInstance(unknown, CreateObjectFlags.UniqueInstance);
        Marshal.Release(unknown);

        Assert.Equal(0, factory.CreateInstance(0, typeof(INotificationActivationCallback).GUID, out var instance));
        var callback = (INotificationActivationCallback)wrappers.GetOrCreateObjectForComInstance(instance, CreateObjectFlags.UniqueInstance);
        Marshal.Release(instance);
        Assert.Equal(0, callback.Activate("app", "Фото 😀", 0, 0));

        Assert.Equal("Фото 😀", clicked);
        Assert.NotEqual(0, factory.CreateInstance(unknown, typeof(INotificationActivationCallback).GUID, out _));
    }

    [Fact]
    public void NoClick_EndsTheWait() => Assert.Null(NotificationActivator.WaitForClick(Guid.NewGuid(), TimeSpan.Zero));

    private static WindowsNotifications Create(NotificationStart start) =>
        new(new AppPaths(Path.Combine(Path.GetTempPath(), "mfc-no-folder")), start, NullLogger<WindowsNotifications>.Instance);
}
