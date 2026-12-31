using MediaFileClassifier.Desktop.Platform;
using static MediaFileClassifier.Desktop.Platform.WindowsFullScreenMonitor;

namespace MediaFileClassifier.Desktop.Tests.Platform;

/// <summary>
/// Tests for <see cref="WindowsFullScreenMonitor"/>, with window styles read from real windows.
/// </summary>
public sealed class WindowsFullScreenMonitorTests
{
    private const uint Popup = 0x16010000;
    private const uint Maximized = 0x17CF0000;
    private const uint Normal = 0x14CF0000;
    private const int AcceptsNotifications = 5;

    private static readonly MonitorInfo Main = new(new PixelBounds(0, 0, 2560, 1440), new PixelBounds(0, 0, 2560, 1392));
    private static readonly MonitorInfo Second = new(new PixelBounds(2560, 0, 4480, 1080), new PixelBounds(2560, 0, 4480, 1032));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void WindowThatFillsAMonitor_IsFullScreen_OnAnyMonitor(int monitor)
    {
        var on = monitor == 1 ? Main : Second;

        // The window in front is a normal one on the other monitor or a small one on the same.
        Assert.True(Check(new WindowInfo(Main, new PixelBounds(100, 100, 900, 700), Normal, 0), new WindowInfo(on, on.Bounds, Popup, 0)));
    }

    [Fact]
    public void MaximizedWindow_IsNotFullScreen_EvenWithAHiddenTaskbar()
    {
        var hiddenTaskbar = Main with { WorkArea = Main.Bounds };

        Assert.False(Check(new WindowInfo(Main, new PixelBounds(-8, -8, 2568, 1400), Maximized, 0)));
        Assert.False(Check(new WindowInfo(hiddenTaskbar, new PixelBounds(-8, -8, 2568, 1448), Maximized, 0)));
    }

    [Fact]
    public void WindowThatWasMaximizedFirst_IsFullScreen_OnceItFitsTheMonitorWithoutACaption()
    {
        const uint withoutCaption = 0x170B0000;
        var hiddenTaskbar = Main with { WorkArea = Main.Bounds };

        Assert.True(Check(new WindowInfo(Main, Main.Bounds, withoutCaption, 0)));
        Assert.False(Check(new WindowInfo(hiddenTaskbar, new PixelBounds(-8, -8, 2568, 1448), withoutCaption, 0)));
    }

    [Fact]
    public void FullScreenWindowBehindAMaximizedOne_DoesntCount()
    {
        Assert.False(Check(
            new WindowInfo(Main, new PixelBounds(-8, -8, 2568, 1400), Maximized, 0),
            new WindowInfo(Main, Main.Bounds, Popup, 0)));
    }

    [Theory]
    [InlineData(0x080800A0u)] // A click-through overlay.
    [InlineData(0x00200080u)] // The desktop.
    [InlineData(0x08000000u)] // A window that never gets the focus.
    public void OverlaysAndTheDesktop_DontCount_AndDontHideWhatIsBehind(uint extendedStyle)
    {
        var overlay = new WindowInfo(Main, Main.Bounds, 0x94000000, extendedStyle);

        Assert.False(Check(overlay));
        Assert.True(Check(overlay, new WindowInfo(Main, Main.Bounds, Popup, 0)));
    }

    [Theory]
    [InlineData(ExclusiveFullScreen, true)]
    [InlineData(NotPresent, false)]
    public void WindowsKnowsOfGamesAndScreenSavers(int state, bool expected)
    {
        Assert.Equal(expected, IsAnyAppFullScreen(state, () => [new WindowInfo(Main, Main.Bounds, Popup, 0)]));
        Assert.Equal(expected, IsAnyAppFullScreen(state, () => []));
    }

    [Fact]
    public void ReadWindows_AnswersOnThisComputer()
    {
        // What's on screen isn't known here, only that reading it works: a build server may have no windows.
        Assert.All(ReadWindows(), window => Assert.True(window.Monitor.Bounds.Cover(window.Monitor.WorkArea)));
        _ = new WindowsFullScreenMonitor().IsAnyAppFullScreen();
    }

    [Fact]
    public void AWindowOfThisApp_NeverCounts_AndHidesWhatIsBehindIt()
    {
        var own = new WindowInfo(Main, Main.Bounds, Popup, 0, IsOwn: true);

        Assert.False(Check(own));
        Assert.False(Check(own, new WindowInfo(Main, Main.Bounds, Popup, 0)));
        Assert.True(Check(own, new WindowInfo(Second, Second.Bounds, Popup, 0)));
    }

    private static bool Check(params WindowInfo[] windows) => IsAnyAppFullScreen(AcceptsNotifications, () => windows);
}
