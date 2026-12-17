using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Infrastructure.NativeDependencies;
using MediaFileClassifier.Testing.Files;

namespace MediaFileClassifier.Infrastructure.Tests.NativeDependencies;

/// <summary>
/// Tests for <see cref="FfmpegProbe"/>.
/// </summary>
public sealed class FfmpegProbeTests : IDisposable
{
    private readonly TemporaryFolder temp = new();

    public FfmpegProbeTests()
    {
        Directory.CreateDirectory(temp.Path);
    }

    [Fact]
    public void Capabilities_IncludeVideoAnalysis()
    {
        Assert.Contains(KnownCapabilities.VideoAnalysis, new FfmpegProbe([temp.Path]).Capabilities);
    }

    [Fact]
    public void GetDefaultSearchDirectories_ListsFfmpegFolderThenItsBinFolderBeforePath()
    {
        var directories = FfmpegProbe.GetDefaultSearchDirectories();
        var ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg");

        Assert.Equal(ffmpeg, directories[0]);
        Assert.Equal(Path.Combine(ffmpeg, "bin"), directories[1]);
        Assert.Equal(directories.Take(2), FfprobeLocator.GetDefaultSearchDirectories().Take(2));
    }

    [Fact]
    public void GetDefaultSearchDirectories_WithTheAppDataFolder_ListsItAndItsBinLastAfterPath()
    {
        var appData = Path.Combine(temp.Path, "ffmpeg");

        var probe = FfmpegProbe.GetDefaultSearchDirectories(appData);
        var locator = FfprobeLocator.GetDefaultSearchDirectories(appData);

        Assert.Equal([appData, Path.Combine(appData, "bin")], probe.TakeLast(2));
        Assert.Equal(probe, locator);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "ffmpeg"), probe[0]);
        Assert.Equal(FfmpegProbe.GetDefaultSearchDirectories().Count + 2, probe.Count);
    }

    [Fact]
    public void FindFolder_ExecutablesInTheAppDataBinFolder_AreFoundByTheLocatorToo()
    {
        var bin = Path.Combine(temp.Path, "ffmpeg", "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg"), "x");
        File.WriteAllText(Path.Combine(bin, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe"), "x");
        var locator = new FfprobeLocator([Path.Combine(temp.Path, "empty"), Path.Combine(temp.Path, "ffmpeg"), bin]);

        Assert.Equal(bin, locator.FindFolder());
        Assert.Equal(bin, locator.FindFfmpegFolder());
    }

    [Fact]
    public async Task ProbeAsync_NoFfmpeg_IsUnavailableWithInstallHint()
    {
        var status = await new FfmpegProbe([temp.Path]).ProbeAsync(TestContext.Current.CancellationToken);

        Assert.False(status.IsAvailable);
        Assert.Equal(CapabilityReasons.FfmpegMissing(), status.Problem);
    }

    [Fact]
    public async Task ProbeAsync_FfmpegWithoutFfprobe_IsUnavailable()
    {
        WriteExecutable("ffmpeg");

        var status = await new FfmpegProbe([temp.Path]).ProbeAsync(TestContext.Current.CancellationToken);

        Assert.False(status.IsAvailable);
        Assert.Equal(CapabilityReasons.FfprobeNotFound, status.Problem?.Code);
    }

    [Fact]
    public async Task ProbeAsync_ExecutablesInBinSubfolder_AreFound()
    {
        var bin = Path.Combine(temp.Path, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "ffmpeg.exe"), "not an executable");
        File.WriteAllText(Path.Combine(bin, "ffprobe.exe"), "not an executable");

        var status = await new FfmpegProbe([temp.Path, bin]).ProbeAsync(TestContext.Current.CancellationToken);

        // Found, then failed to run: it isn't a real executable. "Not found" would mean the folder was skipped.
        Assert.Equal(CapabilityReasons.DependencyFailedToRun, status.Problem?.Code);
    }

    [Fact]
    public async Task ProbeAsync_BrokenExecutable_IsUnavailableAndDoesNotThrow()
    {
        WriteExecutable("ffmpeg");
        WriteExecutable("ffprobe");

        var status = await new FfmpegProbe([temp.Path]).ProbeAsync(TestContext.Current.CancellationToken);

        Assert.False(status.IsAvailable);
        Assert.Equal(CapabilityReasons.DependencyFailedToRun, status.Problem?.Code);
    }

    [Fact]
    public async Task ProbeAsync_InstalledFfmpeg_ReportsVersion()
    {
        var probe = new FfmpegProbe(FfmpegProbe.GetDefaultSearchDirectories());

        var status = await probe.ProbeAsync(TestContext.Current.CancellationToken);

        if (!status.IsAvailable && Equals(status.Problem, CapabilityReasons.FfmpegMissing()))
        {
            Assert.Skip("FFmpeg isn't installed on this machine.");
        }

        Assert.True(status.IsAvailable, status.Problem?.ToString());
        Assert.False(string.IsNullOrEmpty(status.Version));
        Assert.Contains("GPL build", status.Detail, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        temp.Dispose();
    }

    private void WriteExecutable(string name)
        => File.WriteAllText(temp.Combine(OperatingSystem.IsWindows() ? name + ".exe" : name), "not an executable");
}
