#pragma warning disable RS0030 // LibVLC native-clock delays, MFC-1127 leftovers list
using System.Collections.Concurrent;
using System.Diagnostics;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Playback;
using MediaFileClassifier.Infrastructure.Tests.TestSupport;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Playback;

/// <summary>
/// Tests for the LibVLC preview player on the frames route (E14-S06-T01, D070), against the sample clips and the
/// trimmed LibVLC that the tests ship like the app.
/// </summary>
[Collection(TimingTestsCollection.Name)]
public sealed class LibVlcPreviewPlayerTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly LibVlcRuntime runtime = new();
    private readonly RecordingSink sink = new();

    public void Dispose()
    {
        runtime.Dispose();
    }

    [Fact]
    public async Task Probe_LoadsTheTrimmedLibVlc_AndReportsVersion3()
    {
        var probe = new LibVlcProbe(runtime);

        var status = await probe.ProbeAsync(TestContext.Current.CancellationToken);

        Assert.True(status.IsAvailable, status.Detail);
        Assert.StartsWith("3.", status.Version, StringComparison.Ordinal);
        Assert.Equal([KnownCapabilities.VideoPlayback], probe.Capabilities);
    }

    [Theory]
    [InlineData("video-short.mp4", 320, 240, 2.0)]
    [InlineData("video-hevc.mp4", 160, 120, 1.0)]
    [InlineData("video-mov.mov", 192, 108, 3.0)]
    [InlineData("video-mkv.mkv", 176, 144, 3.0)]
    [InlineData("video-webm.webm", 160, 90, 3.0)]
    [InlineData("video-avi.avi", 128, 96, 3.0)]
    public async Task Open_EveryContainer_PausesOnTheFirstFrame_ThenPlaysToTheEnd_AndPlaysAgainFromTheStart(string file, int width, int height, double seconds)
    {
        using var player = CreatePlayer();

        player.Open(Path.Combine(SampleMedia.Directory, file), TimeSpan.Zero, play: false);

        await TestWait.UntilAsync(() => player.State == PlaybackState.Paused, () => $"player.State == PlaybackState.Paused; it's {player.State}");
        Assert.Equal((width, height), sink.LastSize);
        var framesWhilePaused = sink.Frames;
        var pausedAt = player.Position;

        // MFC-1127: LibVLC's media clock is native and real; only time passing can show the position stays.
        await Task.Delay(300, TestContext.Current.CancellationToken);

        // LibVLC may draw the paused picture again, but it doesn't move on.
        Assert.Equal(pausedAt, player.Position);
        Assert.Equal(PlaybackState.Paused, player.State);
        await TestWait.UntilAsync(() => player.Duration > TimeSpan.Zero, () => $"player.Duration > TimeSpan.Zero; it's {player.Duration}");
        Assert.InRange(player.Duration.TotalSeconds, seconds - 0.2, seconds + 0.2);

        var states = RecordStates(player);
        player.Play();
        await TestWait.UntilAsync(() => states.Any(entry => entry.State == PlaybackState.Playing), () => $"the player to play; it's {player.State}");
        await TestWait.UntilAsync(() => player.State == PlaybackState.Ended, () => $"player.State == PlaybackState.Ended; it's {player.State}");
        Assert.True(sink.Frames > framesWhilePaused + 5, $"Only {sink.Frames} frames.");
        Assert.Equal(player.Duration, player.Position);

        states.Clear();
        player.Play();
        await TestWait.UntilAsync(() => states.Any(entry => entry.State == PlaybackState.Playing), () => $"the player to play; it's {player.State}");
        Assert.True(states.First(entry => entry.State == PlaybackState.Playing).Position < player.Duration);
    }

    [Fact]
    public async Task Seek_WhilePaused_ShowsTheFrameThere_AndStaysPaused()
    {
        using var player = CreatePlayer();
        player.Open(SampleMedia.ShortVideo, TimeSpan.Zero, play: false);
        await TestWait.UntilAsync(() => player.State == PlaybackState.Paused && player.Duration > TimeSpan.Zero, () => $"player.State == PlaybackState.Paused && player.Duration > TimeSpan.Zero; it's {player.State}");
        var frames = sink.Frames;

        player.Seek(TimeSpan.FromSeconds(1.2));

        Assert.Equal(TimeSpan.FromSeconds(1.2), player.Position);
        await TestWait.UntilAsync(() => sink.Frames > frames, () => $"sink.Frames > frames; it's {sink.Frames}");
        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.InRange(player.Position.TotalSeconds, 0.8, 1.3);
    }

    [Fact]
    public async Task Seek_PastTheEnd_IsClampedToTheLength()
    {
        using var player = CreatePlayer();
        player.Open(SampleMedia.ShortVideo, TimeSpan.Zero, play: false);
        await TestWait.UntilAsync(() => player.State == PlaybackState.Paused && player.Duration > TimeSpan.Zero, () => $"player.State == PlaybackState.Paused && player.Duration > TimeSpan.Zero; it's {player.State}");

        player.Seek(TimeSpan.FromMinutes(5));

        Assert.Equal(player.Duration, player.Position);
    }

    [Fact]
    public async Task Open_AtATime_StartsThere()
    {
        using var player = CreatePlayer();

        player.Open(SampleMedia.ShortVideo, TimeSpan.FromSeconds(1), play: false);

        await TestWait.UntilAsync(() => player.State == PlaybackState.Paused, () => $"player.State == PlaybackState.Paused; it's {player.State}");
        Assert.InRange(player.Position.TotalSeconds, 0.7, 1.1);
    }

    [Fact]
    public async Task Open_AFileWithNoVideo_FailsAfterTheFirstFrameTimeout()
    {
        using var player = CreatePlayer();

        player.Open(SampleMedia.AudioOnlyMp4, TimeSpan.Zero, play: false);

        await TestWait.UntilAsync(() => player.State == PlaybackState.Failed, () => $"the player to fail; it's {player.State}", LibVlcPreviewPlayer.FirstFrameTimeout + TestWait.DefaultTimeout);
        Assert.NotNull(player.Error);
        Assert.Equal(0, sink.Frames);
    }

    [Fact]
    public async Task Open_AMissingFile_Fails()
    {
        using var player = CreatePlayer();

        player.Open(Path.Combine(SampleMedia.Directory, "no-such-file.mp4"), TimeSpan.Zero, play: false);

        await TestWait.UntilAsync(() => player.State == PlaybackState.Failed, () => $"the player to fail; it's {player.State}", LibVlcPreviewPlayer.FirstFrameTimeout + TestWait.DefaultTimeout);
    }

    [Fact]
    public async Task Close_StopsAndClearsTheFrame_AndPlayDoesNothingAfterwards()
    {
        using var player = CreatePlayer();
        var states = RecordStates(player);
        player.Open(SampleMedia.ShortVideo, TimeSpan.Zero, play: true);
        await TestWait.UntilAsync(() => states.Any(entry => entry.State == PlaybackState.Playing), () => $"the player to play; it's {player.State}");

        player.Close();
        await TestWait.UntilAsync(() => player.State == PlaybackState.Closed, () => $"player.State == PlaybackState.Closed; it's {player.State}");
        player.Play();

        // MFC-1127: the command runs on the player's own queue and leaves no trace when closed; give it time to run.
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.Equal(PlaybackState.Closed, player.State);
        Assert.True(sink.Cleared > 0);
        Assert.Equal(TimeSpan.Zero, player.Duration);
    }

    [Fact]
    public async Task Open_AnotherFile_ReplacesTheFirst()
    {
        using var player = CreatePlayer();
        player.Open(SampleMedia.ShortVideo, TimeSpan.Zero, play: true);

        player.Open(SampleMedia.HevcVideo, TimeSpan.Zero, play: false);

        await TestWait.UntilAsync(() => player.State == PlaybackState.Paused && player.Duration > TimeSpan.Zero, () => $"player.State == PlaybackState.Paused && player.Duration > TimeSpan.Zero; it's {player.State}");
        Assert.Equal((160, 120), sink.LastSize);
        Assert.InRange(player.Duration.TotalSeconds, 0.8, 1.2);
    }

    [Fact]
    public void VolumeAndMute_AreClampedAndKept()
    {
        using var player = CreatePlayer();

        player.Volume = 150;
        player.IsMuted = true;

        Assert.Equal(100, player.Volume);
        Assert.True(player.IsMuted);
        player.Volume = -5;
        Assert.Equal(0, player.Volume);
    }

    [Fact]
    public async Task Frames_AreScaledDownToTheLargestSize()
    {
        using var player = new LibVlcPreviewPlayer(runtime.GetInstance(), sink, 160, 90, NullLogger<LibVlcPreviewPlayer>.Instance);

        player.Open(SampleMedia.ShortVideo, TimeSpan.Zero, play: false);

        await TestWait.UntilAsync(() => player.State == PlaybackState.Paused, () => $"player.State == PlaybackState.Paused; it's {player.State}");
        Assert.Equal((120, 90), sink.LastSize);
    }

    [Fact]
    public async Task Dispose_WhilePlaying_ReturnsQuickly_AndLaterRequestsAreIgnored()
    {
        var player = CreatePlayer();
        var states = RecordStates(player);
        player.Open(SampleMedia.ShortVideo, TimeSpan.Zero, play: true);
        await TestWait.UntilAsync(() => states.Any(entry => entry.State == PlaybackState.Playing), () => $"the player to play; it's {player.State}");

        var stopwatch = Stopwatch.StartNew();
        player.Dispose();
        player.Dispose();
        player.Play();
        player.Seek(TimeSpan.FromSeconds(1));
        stopwatch.Stop();
        TestContext.Current.SendDiagnosticMessage($"Disposing took {stopwatch.ElapsedMilliseconds} ms");

        // A dispose that deadlocks with LibVLC's threads never returns; under 3 s on an idle machine (MFC_PERF_TESTS=1,
        // TestPerformance).
        Assert.True(stopwatch.Elapsed < Timeout, $"Disposing took {stopwatch.Elapsed}.");
        if (TestPerformance.Enabled)
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"Disposing took {stopwatch.Elapsed}.");
        }
    }

    /// <summary>
    /// Records every state from now on, with the position then. A clip of a second or two can end before a slow test
    /// looks, so a test that needs to know that it played can't read the current state.
    /// </summary>
    private static ConcurrentQueue<(PlaybackState State, TimeSpan Position)> RecordStates(LibVlcPreviewPlayer player)
    {
        var states = new ConcurrentQueue<(PlaybackState State, TimeSpan Position)>();
        player.StateChanged += (_, _) => states.Enqueue((player.State, player.Position));
        return states;
    }

    private LibVlcPreviewPlayer CreatePlayer() =>
        new(runtime.GetInstance(), sink, 1280, 720, NullLogger<LibVlcPreviewPlayer>.Instance);

    /// <summary>
    /// Counts the frames and remembers the last frame's size.
    /// </summary>
    private sealed class RecordingSink : IVideoFrameSink
    {
        private int frames;
        private int cleared;
        private long lastSize;

        public int Frames => Volatile.Read(ref frames);

        public int Cleared => Volatile.Read(ref cleared);

        public (int Width, int Height) LastSize
        {
            get
            {
                var size = Interlocked.Read(ref lastSize);
                return ((int)(size >> 32), (int)size);
            }
        }

        public void OnFrame(VideoFrame frame)
        {
            Assert.True(frame.Pixels.Length >= frame.Stride * frame.Height);
            Interlocked.Exchange(ref lastSize, ((long)frame.Width << 32) | (uint)frame.Height);
            Interlocked.Increment(ref frames);
        }

        public void Clear() => Interlocked.Increment(ref cleared);
    }
}
