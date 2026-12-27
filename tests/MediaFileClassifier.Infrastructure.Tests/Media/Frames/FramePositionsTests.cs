using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Media.Frames;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Frames;

/// <summary>
/// Tests for <see cref="FramePositions"/> (E06-S02-T02, T03).
/// </summary>
public sealed class FramePositionsTests
{
    private static readonly FrameSamplingOptions Options = FrameSamplingOptions.Default;

    [Theory]
    [InlineData(0, 4)]
    [InlineData(3, 4)]
    [InlineData(20, 4)]
    [InlineData(24.9, 4)]
    [InlineData(50, 10)]
    [InlineData(80, 16)]
    [InlineData(7200, 16)]
    public void Count_IsOnePerFiveSecondsBetweenFourAndSixteen(double seconds, int expected)
    {
        Assert.Equal(expected, FramePositions.Count(TimeSpan.FromSeconds(seconds), Options));
    }

    [Fact]
    public void Count_FollowsTheOptions()
    {
        var options = new FrameSamplingOptions { MinFrames = 2, MaxFrames = 6, Interval = TimeSpan.FromSeconds(10) };

        Assert.Equal(2, FramePositions.Count(TimeSpan.FromSeconds(5), options));
        Assert.Equal(3, FramePositions.Count(TimeSpan.FromSeconds(35), options));
        Assert.Equal(6, FramePositions.Count(TimeSpan.FromMinutes(5), options));
    }

    [Fact]
    public void ForScenes_ReadsTheMiddleOfEveryScene()
    {
        // Uniform positions (2.5, 7.5, 12.5, 17.5) would miss the scene from 13 to 14.
        Assert.Equal(Seconds(6, 12.5, 13.5, 17), FramePositions.ForScenes(TimeSpan.FromSeconds(20), Seconds(12, 13, 14), Options));
    }

    [Fact]
    public void ForScenes_FewerScenesThanPositions_ReadsTheLongScenesAgain()
    {
        // 50 s get 10 positions: 8 in the 40 s scene, 2 in the 10 s one.
        Assert.Equal(
            Seconds(2.5, 7.5, 12.5, 17.5, 22.5, 27.5, 32.5, 37.5, 42.5, 47.5),
            FramePositions.ForScenes(TimeSpan.FromSeconds(50), Seconds(40), Options));
    }

    [Fact]
    public void ForScenes_MoreScenesThanTheDurationGets_ReadsEveryScene()
    {
        Assert.Equal(Seconds(1, 3, 5, 7, 9, 11), FramePositions.ForScenes(TimeSpan.FromSeconds(12), Seconds(2, 4, 6, 8, 10), Options));
    }

    [Fact]
    public void ForScenes_MoreScenesThanTheMaximum_ReadsTheLongest()
    {
        var options = Options with { MinFrames = 1, MaxFrames = 2 };

        // Scenes of 1, 5, 2 and 4 s.
        Assert.Equal(Seconds(3.5, 10), FramePositions.ForScenes(TimeSpan.FromSeconds(12), Seconds(1, 6, 8), options));
    }

    [Fact]
    public void ForScenes_NeverReadsMoreThanTheMaximum()
    {
        var cuts = Seconds([.. Enumerable.Range(1, 99).Select(cut => (double)cut)]);

        Assert.Equal(Options.MaxFrames, FramePositions.ForScenes(TimeSpan.FromSeconds(100), cuts, Options).Count);
    }

    [Fact]
    public void ForScenes_UnorderedRepeatedAndOutsideCuts_AreCleanedUp()
    {
        Assert.Equal(
            FramePositions.ForScenes(TimeSpan.FromSeconds(20), Seconds(5, 10), Options),
            FramePositions.ForScenes(TimeSpan.FromSeconds(20), Seconds(10, -1, 5, 5, 0, 20, 30), Options));
    }

    [Fact]
    public void ForScenes_WithoutACutInTheVideo_IsEmpty()
    {
        Assert.Empty(FramePositions.ForScenes(TimeSpan.FromSeconds(20), [], Options));
        Assert.Empty(FramePositions.ForScenes(TimeSpan.FromSeconds(20), Seconds(0, 20), Options));
    }

    [Fact]
    public void ForVideo_TakesTheMidpointsOfEqualSlices()
    {
        Assert.Equal(
            [TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(7.5), TimeSpan.FromSeconds(12.5), TimeSpan.FromSeconds(17.5)],
            FramePositions.ForVideo(TimeSpan.FromSeconds(20), Options));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    public void ForVideo_UnknownDuration_TakesTheStart(double? seconds)
    {
        Assert.Equal([TimeSpan.Zero], FramePositions.ForVideo(seconds is { } value ? TimeSpan.FromSeconds(value) : null, Options));
    }

    [Fact]
    public void ForAnimation_VariableDelays_PicksTheFrameShownAtEachPosition()
    {
        // Like gif-variable-delays.gif: 1 s, 1 s, ten of 100 ms, 1 s. Positions 0.5, 1.5, 2.5 and 3.5 s.
        var delays = Delays([1000, 1000, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 1000]);

        Assert.Equal([0, 1, 7, 12], FramePositions.ForAnimation(delays, Options));
    }

    [Fact]
    public void ForAnimation_LongFrameCoveringSeveralPositions_IsPickedOnce()
    {
        // 3.5 s, positions at 0.44, 1.31, 2.19 and 3.06 s: the first three all fall in frame 0.
        var delays = Delays([3000, 100, 100, 100, 100, 100]);

        Assert.Equal([0, 1], FramePositions.ForAnimation(delays, Options));
    }

    [Fact]
    public void ForAnimation_FewerFramesThanTheMinimum_UsesEveryFrame()
    {
        Assert.Equal([0, 1, 2], FramePositions.ForAnimation(Delays([200, 200, 200]), Options));
    }

    [Fact]
    public void ForAnimation_NoDelays_SpreadsByFrameIndex()
    {
        Assert.Equal([1, 3, 5, 7], FramePositions.ForAnimation(Delays([0, 0, 0, 0, 0, 0, 0, 0]), Options));
    }

    [Fact]
    public void ForAnimation_NoFrameInfo_TakesTheFirstFrame()
    {
        Assert.Equal([0], FramePositions.ForAnimation([], Options));
    }

    [Fact]
    public void StartOf_IsTheSumOfTheEarlierDelays()
    {
        var delays = Delays([1000, 1000, 100, 100, 100, 100, 100]);

        Assert.Equal(TimeSpan.Zero, FramePositions.StartOf(delays, 0));
        Assert.Equal(TimeSpan.FromMilliseconds(2500), FramePositions.StartOf(delays, 7));
    }

    private static TimeSpan[] Delays(int[] milliseconds) => [.. milliseconds.Select(value => TimeSpan.FromMilliseconds(value))];

    private static TimeSpan[] Seconds(params double[] seconds) => [.. seconds.Select(TimeSpan.FromSeconds)];
}
