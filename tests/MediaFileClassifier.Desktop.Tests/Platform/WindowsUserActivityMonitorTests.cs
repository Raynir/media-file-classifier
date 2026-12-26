using MediaFileClassifier.Desktop.Platform;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Desktop.Tests.Platform;

/// <summary>
/// Tests for <see cref="WindowsUserActivityMonitor"/>.
/// </summary>
public sealed class WindowsUserActivityMonitorTests
{
    private readonly WindowsUserActivityMonitor monitor = new(NullLogger<WindowsUserActivityMonitor>.Instance);

    [Theory]
    [InlineData(5000u, 2000u, null, 3000)]
    [InlineData(5000u, 2000u, 4000u, 1000)] // Woken after the last input.
    [InlineData(5000u, 4500u, 4000u, 500)] // Input after waking.
    [InlineData(1000u, uint.MaxValue - 999, null, 2000)] // The tick count started again.
    public void SinceInput_CountsFromTheLaterOfInputAndWakeUp(uint now, uint input, uint? resumed, int expectedMilliseconds) =>
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMilliseconds), WindowsUserActivityMonitor.SinceInput(now, input, resumed));

    [Fact]
    public void LockAndUnlock_AreReportedAndRead()
    {
        var raised = 0;
        monitor.Changed += (_, _) => raised++;
        Assert.False(monitor.Read().IsLocked);

        monitor.OnMessage(WindowsUserActivityMonitor.SessionChangeMessage, WindowsUserActivityMonitor.SessionLock);
        Assert.True(monitor.Read().IsLocked);

        monitor.OnMessage(WindowsUserActivityMonitor.SessionChangeMessage, WindowsUserActivityMonitor.SessionUnlock);
        Assert.False(monitor.Read().IsLocked);
        Assert.Equal(2, raised);
    }

    [Fact]
    public void WakingUp_RaisesChanged_AndOtherMessagesDont()
    {
        var raised = 0;
        monitor.Changed += (_, _) => raised++;

        monitor.OnMessage(WindowsPowerStatus.PowerBroadcastMessage, WindowsPowerStatus.PowerStatusChange);
        monitor.OnMessage(WindowsUserActivityMonitor.SessionChangeMessage, 5); // WTS_SESSION_LOGON
        Assert.Equal(0, raised);

        monitor.OnMessage(WindowsPowerStatus.PowerBroadcastMessage, WindowsPowerStatus.ResumeAutomatic);
        Assert.Equal(1, raised);
    }
}
