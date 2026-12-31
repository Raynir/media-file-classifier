using MediaFileClassifier.Desktop.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;

namespace MediaFileClassifier.Desktop.Tests.Notifications;

/// <summary>
/// Tests for a start by a click on a Windows notification (D1351), with the arguments that Windows gives (MFC-1243).
/// </summary>
public sealed class NotificationStartTests
{
    private static readonly NotificationIdentity Identity = NotificationIdentity.Test;

    [Fact]
    public void OrdinaryStart_DoesNotWait_AndKeepsItsArguments()
    {
        string[] args = ["--data-dir", @"D:\Data"];

        var start = NotificationStart.Read(args, Identity, _ => throw new InvalidOperationException("Waited."));

        Assert.Equal((Identity, null, null), (start.Identity, start.Launch, start.ExitCode));
        Assert.Same(args, start.Arguments);
    }

    [Fact]
    public void ClickStart_GivesTheClick_AndDropsWhatWindowsAdded()
    {
        var launch = new NotificationLaunch(Guid.NewGuid(), @"D:\Library", 1, Data: null);

        var start = NotificationStart.Read(
            ["--notification-activated", "--windows-notifications", "-Embedding"],
            Identity,
            classId => classId == Identity.ClassId ? launch.ToString() : null);

        Assert.Null(start.ExitCode);
        Assert.Equal(["--windows-notifications"], start.Arguments);
        Assert.Equal(new SystemNotificationClick(launch.Entry, @"D:\Library", 1), start.Launch?.ToClick());
    }

    [Fact]
    public void ClickOfACopyWithItsOwnDataFolder_StartsWithThatFolder()
    {
        var start = NotificationStart.Read(["--notification-activated"], Identity, _ => new NotificationLaunch(null, null, null, @"D:\Data").ToString());

        Assert.Equal(["--data-dir", @"D:\Data"], start.Arguments);
    }

    [Fact]
    public void NoClickInTime_OrNotInstalled_Ends()
    {
        Assert.Equal(0, NotificationStart.Read(["--notification-activated"], Identity, _ => null).ExitCode);
        Assert.Equal(0, NotificationStart.Read(["--notification-activated"], null, _ => "{}").ExitCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("entry=first")]
    [InlineData("{\"entry\":\"not an ID\"}")]
    [InlineData("{\"library\":\"..\\\\relative\",\"data\":\"C:relative\",\"button\":-1}")]
    public void ClickThatCannotBeRead_StillOpensTheApp(string? text) =>
        Assert.Equal(new NotificationLaunch(null, null, null, null), NotificationLaunch.Parse(text));
}
