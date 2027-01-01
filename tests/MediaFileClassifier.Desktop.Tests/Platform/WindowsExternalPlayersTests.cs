using MediaFileClassifier.Desktop.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Files;
using MediaFileClassifier.Testing.Files;

namespace MediaFileClassifier.Desktop.Tests.Platform;

public sealed class WindowsExternalPlayersTests : IDisposable
{
    private readonly TemporaryFolder folder = new();

    public void Dispose() => folder.Dispose();

    [Fact]
    public void Find_PrefersAppPathsThenProgramFiles()
    {
        var registered = Create(@"elsewhere\vlc.exe");
        var installed = Create(@"pf\VideoLAN\VLC\vlc.exe");

        Assert.Equal(registered, Players(name => $"\"{registered}\"").Find(VideoPlayerKind.Vlc));
        Assert.Equal(installed, Players(name => folder.Combine("gone", name)).Find(VideoPlayerKind.Vlc));
    }

    [Theory]
    [InlineData(VideoPlayerKind.Mpchc, @"pf\K-Lite Codec Pack\MPC-HC64\mpc-hc64.exe")]
    [InlineData(VideoPlayerKind.Mpchc, @"pf\MPC-HC\mpc-hc.exe")]
    [InlineData(VideoPlayerKind.Mpv, @"pf\mpv\mpv.exe")]
    public void Find_UsualFolders(VideoPlayerKind kind, string path)
    {
        var program = Create(path);

        Assert.Equal(program, Players().Find(kind));
    }

    [Fact]
    public void Find_PathIsSearchedForMpvOnly_AndOnlyFullFolders()
    {
        var mpv = Create(@"tools\mpv.exe");
        Create(@"tools\vlc.exe");
        var players = Players(searchPath: $"relative;;\"{Path.GetDirectoryName(mpv)}\"");

        Assert.Equal(mpv, players.Find(VideoPlayerKind.Mpv));
        Assert.Null(players.Find(VideoPlayerKind.Vlc));
    }

    [Theory]
    [InlineData(VideoPlayerKind.Default)]
    [InlineData(VideoPlayerKind.Custom)]
    [InlineData(VideoPlayerKind.Vlc)]
    public void Find_NothingInstalled_IsNull(VideoPlayerKind kind) => Assert.Null(Players().Find(kind));

    [Theory]
    [InlineData("player.bat")]
    [InlineData("player.cmd")]
    [InlineData("player")]
    public async Task Start_NotAnExe_IsNeverStarted(string name)
    {
        var program = Create(name);

        Assert.False(Players().Exists(program));
        Assert.Equal(ExternalPlayerStart.CouldNotStart, await StartAsync(program));
    }

    [Fact]
    public async Task Start_MissingProgram_IsNotFound()
        => Assert.Equal(ExternalPlayerStart.ProgramNotFound, await StartAsync(folder.Combine("gone.exe")));

    [Fact]
    public async Task Start_ProgramWindowsRefuses_CouldNotStart()
        => Assert.Equal(ExternalPlayerStart.CouldNotStart, await StartAsync(Create("broken.exe")));

    [Fact]
    public async Task Start_MissingVideo_Throws()
    {
        var launch = new ExternalPlayerLaunch(
            Create("p.exe"), "{file}", new FileLocation(LocalFolder.ToHandle(folder.Path), "gone.mp4"), TimeSpan.Zero);

        await Assert.ThrowsAsync<FileNotFoundException>(() => Players().StartAsync(launch, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void StartInfo_KeepsEveryArgumentApart_WithoutAShell()
    {
        var startInfo = WindowsExternalPlayers.CreateStartInfo(@"C:\p.exe", ["--start=1", "--", @"D:\a ""b"" & c.mp4"]);

        Assert.False(startInfo.UseShellExecute);
        Assert.Empty(startInfo.Arguments);
        Assert.Equal(["--start=1", "--", @"D:\a ""b"" & c.mp4"], startInfo.ArgumentList);
    }

    private Task<ExternalPlayerStart> StartAsync(string program)
    {
        Create("clip.mp4");
        var launch = new ExternalPlayerLaunch(
            program, "{file}", new FileLocation(LocalFolder.ToHandle(folder.Path), "clip.mp4"), TimeSpan.Zero);
        return Players().StartAsync(launch, TestContext.Current.CancellationToken);
    }

    private WindowsExternalPlayers Players(Func<string, string?>? appPath = null, string? searchPath = null)
        => new(appPath ?? (_ => null), [folder.Combine("pf"), string.Empty], () => searchPath);

    private string Create(string relative)
    {
        var path = folder.Combine(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }
}
