using MediaFileClassifier.Desktop.Platform;

namespace MediaFileClassifier.Desktop.Tests.Platform;

public sealed class ScreenKeeperTests
{
    [Fact]
    public void Hold_AsksOnce_AndGivesTheScreenBackWithTheLastRelease()
    {
        var states = new List<uint>();
        var keeper = new ScreenKeeper(states.Add);

        var first = keeper.Hold();
        var second = keeper.Hold();
        first.Dispose();
        first.Dispose();

        Assert.Equal([ScreenKeeper.Awake], states);
        second.Dispose();
        Assert.Equal([ScreenKeeper.Awake, ScreenKeeper.Continuous], states);
    }
}
