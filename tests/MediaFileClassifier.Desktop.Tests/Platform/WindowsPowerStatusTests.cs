using MediaFileClassifier.Desktop.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Desktop.Tests.Platform;

/// <summary>
/// Tests for <see cref="WindowsPowerStatus"/>.
/// </summary>
public sealed class WindowsPowerStatusTests
{
    [Theory]
    [InlineData(0, PowerSource.Battery)]
    [InlineData(1, PowerSource.Mains)]
    [InlineData(255, PowerSource.Unknown)]
    public void ToSource_TranslatesTheLineStatus(byte lineStatus, PowerSource expected) =>
        Assert.Equal(expected, WindowsPowerStatus.ToSource(lineStatus));

    [Theory]
    [InlineData(0, true)] // Between low and high, not charging.
    [InlineData(1, true)] // High.
    [InlineData(4 | 8, true)] // Critical and charging.
    [InlineData(128, false)]
    [InlineData(255, false)] // Unknown.
    public void ToHasBattery_TranslatesTheBatteryFlag(byte batteryFlag, bool expected) =>
        Assert.Equal(expected, WindowsPowerStatus.ToHasBattery(batteryFlag));

    [Fact]
    public void Source_ReadsWindows()
    {
        var status = new WindowsPowerStatus();

        Assert.True(status.IsAvailable);
        Assert.True(Enum.IsDefined(status.Source));
    }

    [Theory]
    [InlineData(WindowsPowerStatus.PowerBroadcastMessage, WindowsPowerStatus.PowerStatusChange, 1)]
    [InlineData(WindowsPowerStatus.PowerBroadcastMessage, WindowsPowerStatus.ResumeAutomatic, 1)]
    [InlineData(WindowsPowerStatus.PowerBroadcastMessage, 0x0004, 0)] // PBT_APMSUSPEND
    [InlineData(0x0219u, WindowsPowerStatus.PowerStatusChange, 0)]
    public void OnMessage_RaisesChangedForPowerChangesAndWakeUps(uint message, int wParam, int expected)
    {
        var status = new WindowsPowerStatus();
        var raised = 0;
        var resumed = 0;
        status.Changed += (_, _) => raised++;
        status.Resumed += (_, _) => resumed++;

        status.OnMessage(message, wParam);

        Assert.Equal(expected, raised);
        Assert.Equal(wParam == WindowsPowerStatus.ResumeAutomatic ? 1 : 0, resumed);
    }
}
