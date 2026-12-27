using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Media.Frames;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.Timing;
using static MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails.ThumbnailTestSupport;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Frames;

/// <summary>
/// Tests for <see cref="SceneDetector"/> (E06-S13-T01). Tests that run FFmpeg skip where it isn't installed, such as on CI.
/// </summary>
public sealed class SceneDetectorTests
{
    private static readonly FrameSamplingOptions Options = FrameSamplingOptions.Default;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string FfmpegFolder => new FfprobeLocator(FfprobeLocator.GetDefaultSearchDirectories()).FindFfmpegFolder()!;

    [Fact]
    public void BuildArguments_FullPass_DecodesEveryFrame()
    {
        var arguments = SceneDetector.BuildArguments("clip.mp4", full: true, 0.2);

        Assert.DoesNotContain("-skip_frame", arguments);
        Assert.Contains(arguments, argument => argument.Contains("gt(scene,0.2)", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildArguments_FastPass_SkipsToCodecKeyframesBeforeTheInput()
    {
        var arguments = SceneDetector.BuildArguments("clip.mp4", full: false, 0.2).ToList();

        Assert.Equal("nokey", arguments[arguments.IndexOf("-skip_frame") + 1]);
        Assert.True(arguments.IndexOf("-skip_frame") < arguments.IndexOf("-i"));
    }

    [Theory]
    [InlineData(1, 10, 60)]
    [InlineData(10, 10, 60)]
    [InlineData(11, 10, 60)]
    [InlineData(120, 10, 60)]
    [InlineData(11, 30, 120)]
    [InlineData(60, 60, 360)]
    [InlineData(5, 0, 60)]
    public void TimeLimit_GrowsWithTheDurationInAFullPassOnly(int minutes, int fullLimitMinutes, int expectedSeconds)
    {
        var options = Options with { FullSceneDetectionLimit = TimeSpan.FromMinutes(fullLimitMinutes) };

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), SceneDetector.TimeLimit(TimeSpan.FromMinutes(minutes), options));
    }

    [Fact]
    public void ParseCuts_ReadsTheTimes_AndIgnoresOtherLines()
    {
        const string Output = "frame:0    pts:10      pts_time:5\r\nlavfi.scene_score=0.41\r\nframe:1    pts:25      pts_time:12.5\r\nlavfi.scene_score=0.9\r\nframe:2 pts:NOPTS pts_time:nan\r\n";

        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(12.5)], SceneDetector.ParseCuts(Output));
        Assert.Empty(SceneDetector.ParseCuts(string.Empty));
    }

    [Fact]
    public async Task FindCutsAsync_ActionVideo_FindsEveryCut()
    {
        RequireFfmpeg();

        var cuts = await SceneDetector.FindCutsAsync(FfmpegFolder, SampleMedia.ActionVideo, TimeSpan.FromSeconds(80), Options, Token);

        Assert.Equal(Enumerable.Range(1, 15).Select(cut => TimeSpan.FromSeconds(cut * 5)), cuts);
    }

    [Fact]
    public async Task FindCutsAsync_StaticCamera_FindsNone()
    {
        RequireFfmpeg();

        Assert.Empty(await SceneDetector.FindCutsAsync(FfmpegFolder, SampleMedia.StaticCameraVideo, TimeSpan.FromSeconds(80), Options, Token));
    }

    [Fact]
    public async Task FindCutsAsync_NotAVideo_Throws()
    {
        RequireFfmpeg();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SceneDetector.FindCutsAsync(FfmpegFolder, SampleMedia.AudioOnlyMp4, TimeSpan.FromSeconds(2), Options, Token));
    }

    [Fact]
    public async Task RunAsync_Cancelled_StopsFfmpeg()
    {
        RequireFfmpeg();
        using var folder = new TemporaryFolder();
        var file = Path.Combine(folder.Path, "endless.nut");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var run = SceneDetector.RunAsync(FfmpegFolder, Endless(file), Timeout.InfiniteTimeSpan, cancellation.Token);
        await TestWait.UntilAsync(() => File.Exists(file), () => "FFmpeg didn't start writing.");

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        // Windows refuses to delete the file while FFmpeg, a child of a package-manager shim or not, still writes it.
        File.Delete(file);
    }

    [Fact]
    public async Task RunAsync_OverTheTimeLimit_StopsFfmpeg_AndThrowsATimeout()
    {
        RequireFfmpeg();
        using var folder = new TemporaryFolder();
        var file = Path.Combine(folder.Path, "endless.nut");

        await Assert.ThrowsAsync<TimeoutException>(() => SceneDetector.RunAsync(FfmpegFolder, Endless(file), TimeSpan.FromMilliseconds(500), Token));

        File.Delete(file);
    }

    [Fact]
    public async Task RunAsync_AlreadyCancelled_DoesNotStartFfmpeg()
    {
        // The folder has no FFmpeg, so starting it would throw another exception.
        using var folder = new TemporaryFolder();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SceneDetector.RunAsync(folder.Path, [], TimeSpan.FromSeconds(60), new CancellationToken(canceled: true)));
    }

    // -re holds it to real time, so an endless run writes little.
    private static IReadOnlyList<string> Endless(string file) =>
        ["-nostdin", "-loglevel", "error", "-re", "-f", "lavfi", "-i", "testsrc=size=64x48:rate=5", "-flush_packets", "1", "-c:v", "rawvideo", "-f", "nut", file];
}
