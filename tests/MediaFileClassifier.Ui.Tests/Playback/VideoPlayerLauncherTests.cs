using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Playback;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.UseCases.Common.Notifications;

namespace MediaFileClassifier.Ui.Tests.Playback;

public sealed class VideoPlayerLauncherTests
{
    private static readonly FileLocation Video = new(new FolderHandle(@"D:\Videos", "Videos"), "a.mp4");
    private static readonly TimeSpan Moment = TimeSpan.FromSeconds(84);

    private readonly InMemorySettingsStore store = new();
    private readonly FakeExternalPlayers players = new();
    private readonly FakeTextClipboard clipboard = new();
    private readonly Notifications notifications = new();

    [Theory]
    [InlineData(VideoPlayerKind.Default, "", "Open in player", "Open in player at 01:24, opens another app")]
    [InlineData(VideoPlayerKind.Vlc, "", "Open in VLC", "Open in VLC at 01:24, opens another app")]
    [InlineData(VideoPlayerKind.Mpchc, "", "Open in MPC-HC", "Open in MPC-HC at 01:24, opens another app")]
    [InlineData(VideoPlayerKind.Custom, "PotPlayer", "Open in PotPlayer", "Open in PotPlayer at 01:24, opens another app")]
    [InlineData(VideoPlayerKind.Custom, "", "Open in zoom", "Open in zoom at 01:24, opens another app")]
    public void ButtonText_NamesTheChosenPlayer(VideoPlayerKind kind, string name, string text, string accessible)
    {
        store.SetValue(KnownSettings.VideoPlayerName, name);
        store.SetValue(KnownSettings.VideoPlayerPath, @"C:\Tools\zoom.exe");
        var launcher = Create(kind);

        Assert.Equal(text, launcher.ButtonText);
        Assert.Equal(accessible, launcher.AccessibleName(Moment));
    }

    [Fact]
    public async Task Open_ChosenPlayer_StartsItWithItsPreset_AndCopiesNothing()
    {
        players.Install(VideoPlayerKind.Mpv, @"C:\mpv\mpv.exe");
        store.SetValue(KnownSettings.VideoPlayerPath, @"C:\mpv\mpv.exe");

        await Create(VideoPlayerKind.Mpv).OpenAsync(Video, Moment);

        Assert.Equal(
            new ExternalPlayerLaunch(@"C:\mpv\mpv.exe", ExternalPlayerTemplate.Preset(VideoPlayerKind.Mpv)!, Video, Moment),
            Assert.Single(players.Started));
        Assert.Null(clipboard.Text);
        Assert.Empty(notifications.Sent);
    }

    [Fact]
    public async Task Open_CustomPlayer_UsesItsArguments_FromTheStartWithoutAMoment()
    {
        players.Programs.Add(@"C:\p.exe");
        store.SetValue(KnownSettings.VideoPlayerPath, @"C:\p.exe");
        store.SetValue(KnownSettings.VideoPlayerArguments, "{file} /seek={time}");

        await Create(VideoPlayerKind.Custom).OpenAsync(Video, null);

        var launch = Assert.Single(players.Started);
        Assert.Equal(("{file} /seek={time}", TimeSpan.Zero), (launch.Arguments, launch.Start));
    }

    [Fact]
    public async Task Open_ProgramMoved_IsFoundAgainAndRemembered()
    {
        players.Install(VideoPlayerKind.Vlc, @"D:\new\vlc.exe");
        store.SetValue(KnownSettings.VideoPlayerPath, @"C:\old\vlc.exe");

        await Create(VideoPlayerKind.Vlc).OpenAsync(Video, Moment);

        Assert.Equal(@"D:\new\vlc.exe", Assert.Single(players.Started).ProgramPath);
        Assert.Equal(@"D:\new\vlc.exe", store.Get(KnownSettings.VideoPlayerPath));
    }

    [Theory]
    [InlineData(ExternalPlayerStart.ProgramNotFound, "VLC wasn't found.")]
    [InlineData(ExternalPlayerStart.CouldNotStart, "VLC couldn't be started.")]
    public async Task Open_PlayerFails_SaysSoAndOffersTheDefaultApp(ExternalPlayerStart result, string message)
    {
        players.Install(VideoPlayerKind.Vlc, @"C:\vlc.exe");
        players.Result = result;
        var platform = new OpeningPlatform();

        await Create(VideoPlayerKind.Vlc, platform).OpenAsync(Video, Moment);

        var notification = Assert.Single(notifications.Sent);
        Assert.Equal((message, NotificationSeverity.Error), (notification.Message, notification.Severity));
        Assert.Equal("Use default app", notification.Action!.Label);
        Assert.Empty(platform.Opened);

        await notification.Action.Run!();

        Assert.Equal([Video], platform.Opened);
        Assert.Equal("01:24", clipboard.Text);
    }

    [Fact]
    public async Task Open_PresetNotInstalled_IsNotStarted()
    {
        await Create(VideoPlayerKind.Mpchc).OpenAsync(Video, Moment);

        Assert.Empty(players.Started);
        Assert.Equal("MPC-HC wasn't found.", Assert.Single(notifications.Sent).Message);
    }

    [Theory]
    [InlineData(84, "01:24")]
    [InlineData(null, null)]
    public async Task Open_DefaultApp_CopiesTheTimeAndSaysSo(int? seconds, string? copied)
    {
        var platform = new OpeningPlatform();

        await Create(VideoPlayerKind.Default, platform).OpenAsync(Video, seconds is { } value ? TimeSpan.FromSeconds(value) : null);

        Assert.Equal([Video], platform.Opened);
        Assert.Equal(copied, clipboard.Text);
        Assert.Equal(
            copied is null ? [] : ["Copied 01:24. Seek to it in your player."],
            notifications.Sent.Select(notification => notification.Message));
        Assert.All(notifications.Sent, notification => Assert.True(notification.AlwaysShow));
        Assert.Empty(players.Started);
    }

    [Fact]
    public async Task Open_DefaultAppFails_CopiesNothing()
    {
        var platform = new OpeningPlatform { Failure = new FileNotFoundException() };

        await Create(VideoPlayerKind.Default, platform).OpenAsync(Video, Moment);

        Assert.Null(clipboard.Text);
        Assert.Empty(notifications.Sent);
    }

    private VideoPlayerLauncher Create(VideoPlayerKind kind, OpeningPlatform? platform = null)
    {
        store.SetValue(KnownSettings.VideoPlayer, kind);
        return new VideoPlayerLauncher(Localizer.Current, store, players, platform, clipboard, notifications);
    }

    private sealed class Notifications : INotificationService
    {
        public List<Notification> Sent { get; } = [];

        public void Notify(Notification notification) => Sent.Add(notification);
    }
}
