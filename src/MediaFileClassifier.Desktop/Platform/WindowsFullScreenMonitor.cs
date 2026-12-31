using System.Runtime.InteropServices;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Finds apps in full screen on Windows (E05-S06-T04): on each monitor, the front window among those that fill it
/// decides. Windows' own query, <c>SHQueryUserNotificationState</c>, misses the other monitors, so it's only asked for
/// games in exclusive full screen and for screen savers.
/// </summary>
internal sealed unsafe class WindowsFullScreenMonitor : IFullScreenMonitor
{
    /// <summary>
    /// <c>QUNS_NOT_PRESENT</c>: a screen saver runs, or the session is locked or switched away.
    /// </summary>
    internal const int NotPresent = 1;

    /// <summary>
    /// <c>QUNS_RUNNING_D3D_FULL_SCREEN</c>.
    /// </summary>
    internal const int ExclusiveFullScreen = 3;

    private const uint Maximized = 0x01000000;
    private const uint Caption = 0x00C00000;

    // WS_EX_TRANSPARENT, WS_EX_TOOLWINDOW and WS_EX_NOACTIVATE: overlays and the desktop itself, which aren't apps in
    // full screen.
    private const uint NotAnApp = 0x00000020 | 0x00000080 | 0x08000000;

    /// <summary>
    /// What a window that is on screen looks like.
    /// </summary>
    /// <param name="Monitor">The monitor it's on.</param>
    /// <param name="Bounds">Its bounds, in pixels.</param>
    /// <param name="Style">Its style.</param>
    /// <param name="ExtendedStyle">Its extended style.</param>
    /// <param name="IsOwn">A window of this app, which covers what's behind it but never counts.</param>
    internal readonly record struct WindowInfo(MonitorInfo Monitor, PixelBounds Bounds, uint Style, uint ExtendedStyle, bool IsOwn = false);

    /// <summary>
    /// A monitor.
    /// </summary>
    /// <param name="Bounds">Its bounds, in pixels.</param>
    /// <param name="WorkArea">Its bounds without the taskbar.</param>
    internal readonly record struct MonitorInfo(PixelBounds Bounds, PixelBounds WorkArea);

    /// <summary>
    /// <c>RECT</c>.
    /// </summary>
    /// <param name="Left">The left edge.</param>
    /// <param name="Top">The top edge.</param>
    /// <param name="Right">The right edge.</param>
    /// <param name="Bottom">The bottom edge.</param>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct PixelBounds(int Left, int Top, int Right, int Bottom)
    {
        /// <summary>
        /// Gets whether these bounds cover others.
        /// </summary>
        /// <param name="other">The other bounds.</param>
        /// <returns><see langword="true"/> if nothing of the others is outside.</returns>
        public bool Cover(PixelBounds other) =>
            Left <= other.Left && Top <= other.Top && Right >= other.Right && Bottom >= other.Bottom;
    }

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <inheritdoc />
    public bool IsAnyAppFullScreen()
    {
        var known = NativeMethods.SHQueryUserNotificationState(out var state) >= 0;
        return IsAnyAppFullScreen(known ? state : 0, ReadWindows);
    }

    /// <summary>
    /// Decides from the notification state and the windows.
    /// </summary>
    /// <param name="notificationState">The <c>QUERY_USER_NOTIFICATION_STATE</c>, or 0 when it's unknown.</param>
    /// <param name="readWindows">Reads the windows on screen, front to back, when they matter.</param>
    /// <returns><see langword="true"/> if an app is in full screen.</returns>
    internal static bool IsAnyAppFullScreen(int notificationState, Func<IReadOnlyList<WindowInfo>> readWindows)
    {
        if (notificationState is NotPresent or ExclusiveFullScreen)
        {
            return notificationState == ExclusiveFullScreen;
        }

        // This app in full screen (its viewer, E14-S08) is the user's own activity, not another app's.
        // A full-screen window behind a maximized one isn't seen, so the user isn't watching it.
        return readWindows()
            .Where(window => (window.ExtendedStyle & NotAnApp) == 0 && window.Bounds.Cover(window.Monitor.WorkArea))
            .DistinctBy(window => window.Monitor)
            .Any(window => !window.IsOwn && FillsItsMonitor(window));
    }

    // A browser that was maximized keeps that style in full screen, but it loses its caption and fits the monitor. A
    // window that is only maximized has a caption or sticks out by its hidden border, also where the taskbar hides.
    private static bool FillsItsMonitor(WindowInfo window) =>
        (window.Style & Maximized) == 0
            ? window.Bounds.Cover(window.Monitor.Bounds)
            : (window.Style & Caption) != Caption && window.Bounds == window.Monitor.Bounds;

    /// <summary>
    /// Reads the visible windows, front to back.
    /// </summary>
    /// <returns>The windows.</returns>
    internal static IReadOnlyList<WindowInfo> ReadWindows()
    {
        var windows = new List<WindowInfo>();
        var handle = GCHandle.Alloc(windows);
        try
        {
            NativeMethods.EnumWindows(&AddWindow, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return windows;
    }

    [UnmanagedCallersOnly]
    private static int AddWindow(nint window, nint parameter)
    {
        // Windows of other virtual desktops and suspended store apps are visible but cloaked.
        if (NativeMethods.IsWindowVisible(window)
            && !NativeMethods.IsIconic(window)
            && (NativeMethods.DwmGetWindowAttribute(window, NativeMethods.DwmCloaked, out var cloaked, sizeof(int)) < 0 || cloaked == 0)
            && NativeMethods.GetWindowRect(window, out var bounds))
        {
            var monitor = new NativeMethods.MonitorInfoData { Size = (uint)sizeof(NativeMethods.MonitorInfoData) };
            _ = NativeMethods.GetWindowThreadProcessId(window, out var processId);
            if (NativeMethods.GetMonitorInfoW(NativeMethods.MonitorFromWindow(window, NativeMethods.NearestMonitor), ref monitor)
                && GCHandle.FromIntPtr(parameter).Target is List<WindowInfo> windows)
            {
                windows.Add(new WindowInfo(
                    new MonitorInfo(monitor.Monitor, monitor.WorkArea),
                    bounds,
                    (uint)NativeMethods.GetWindowLongW(window, NativeMethods.WindowStyle),
                    (uint)NativeMethods.GetWindowLongW(window, NativeMethods.WindowExtendedStyle),
                    processId == (uint)Environment.ProcessId));
            }
        }

        return 1;
    }
}
