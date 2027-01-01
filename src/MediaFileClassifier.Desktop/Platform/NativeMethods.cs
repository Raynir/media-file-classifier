using System.Runtime.InteropServices;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Windows functions used by <see cref="WindowsKeyboardLayout"/>, <see cref="WindowsPowerStatus"/>,
/// <see cref="WindowsUserActivityMonitor"/>, <see cref="WindowsFullScreenMonitor"/>,
/// <see cref="WindowsShutdownBlocker"/>, <see cref="WindowsAnimationSettings"/> and the <c>--benchmark</c> console output.
/// </summary>
internal static unsafe partial class NativeMethods
{
    /// <summary>
    /// <c>DWMWA_CLOAKED</c>.
    /// </summary>
    internal const uint DwmCloaked = 14;

    /// <summary>
    /// <c>SPI_GETCLIENTAREAANIMATION</c>.
    /// </summary>
    internal const uint ClientAreaAnimation = 0x1042;

    /// <summary>
    /// <c>MONITOR_DEFAULTTONEAREST</c>.
    /// </summary>
    internal const uint NearestMonitor = 2;

    /// <summary>
    /// <c>GWL_STYLE</c>.
    /// </summary>
    internal const int WindowStyle = -16;

    /// <summary>
    /// <c>GWL_EXSTYLE</c>.
    /// </summary>
    internal const int WindowExtendedStyle = -20;

    /// <summary>
    /// <c>SystemParametersInfo</c> with <see cref="ClientAreaAnimation"/>.
    /// </summary>
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetClientAreaAnimation(uint action, uint param, out int value, uint flags);

    /// <summary>
    /// Says why a window holds up a shutdown.
    /// </summary>
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShutdownBlockReasonCreate(nint window, string reason);

    /// <summary>
    /// Takes the reason back.
    /// </summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShutdownBlockReasonDestroy(nint window);

    /// <summary>
    /// Gets the keyboard layout of a thread; 0 is the calling thread.
    /// </summary>
    [LibraryImport("user32.dll")]
    internal static partial nint GetKeyboardLayout(uint threadId);

    /// <summary>
    /// Translates between scan codes and virtual keys in a layout.
    /// </summary>
    [LibraryImport("user32.dll")]
    internal static partial uint MapVirtualKeyExW(uint code, uint mapType, nint layout);

    /// <summary>
    /// Gets the characters a key types with no modifiers held, in a layout.
    /// </summary>
    /// <param name="virtualKey">The virtual key.</param>
    /// <param name="scanCode">The scan code.</param>
    /// <param name="buffer">Receives the characters.</param>
    /// <param name="flags">Flags; 4 keeps the keyboard state unchanged.</param>
    /// <param name="layout">The keyboard layout.</param>
    /// <returns>The number of characters, or -1 for a dead key.</returns>
    internal static int ToUnicodeEx(uint virtualKey, uint scanCode, Span<char> buffer, uint flags, nint layout)
    {
        var keyState = stackalloc byte[256];
        fixed (char* characters = buffer)
        {
            return ToUnicodeEx(virtualKey, scanCode, keyState, characters, buffer.Length, flags, layout);
        }
    }

    [LibraryImport("user32.dll")]
    private static partial int ToUnicodeEx(
        uint virtualKey, uint scanCode, byte* keyState, char* buffer, int bufferSize, uint flags, nint layout);

    /// <summary>
    /// Gets a standard handle of the process; zero when it has none, as a GUI program started without redirection.
    /// </summary>
    [LibraryImport("kernel32.dll")]
    internal static partial nint GetStdHandle(int standardHandle);

    /// <summary>
    /// Attaches the process to the console of another process; <c>uint.MaxValue</c> is its parent.
    /// </summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AttachConsole(uint processId);

    /// <summary>
    /// Says what the calling thread needs to stay on; with <c>ES_CONTINUOUS</c> until the thread says otherwise.
    /// Returns the previous state, or 0 if it failed.
    /// </summary>
    [LibraryImport("kernel32.dll")]
    internal static partial uint SetThreadExecutionState(uint state);

    /// <summary>
    /// Gets the power source and the battery's state.
    /// </summary>
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetSystemPowerStatus(out SystemPowerStatus status);

    /// <summary>
    /// Gets when the session last had input, as a tick count.
    /// </summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>
    /// Gets the clock <see cref="GetLastInputInfo"/> uses: milliseconds since Windows started, including sleep.
    /// </summary>
    [LibraryImport("kernel32.dll")]
    internal static partial uint GetTickCount();

    /// <summary>
    /// Sends <c>WM_WTSSESSION_CHANGE</c> to a window; flags 0 is for the window's own session only.
    /// </summary>
    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSRegisterSessionNotification(nint window, uint flags);

    /// <summary>
    /// Gets whether notifications may show, e.g. not over a game; a negative result is an error.
    /// </summary>
    [LibraryImport("shell32.dll")]
    internal static partial int SHQueryUserNotificationState(out int state);

    /// <summary>
    /// Calls back for each top-level window, front to back.
    /// </summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint parameter);

    /// <summary>
    /// Gets whether a window is shown, even if others cover it.
    /// </summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWindowVisible(nint window);

    /// <summary>
    /// Finds a top-level window by its class.
    /// </summary>
    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint FindWindow(string className, string? title);

    /// <summary>
    /// Lets another process bring its window to the front, which only the process the user works with may do.
    /// </summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AllowSetForegroundWindow(int processId);

    /// <summary>
    /// Gets whether a window is minimized.
    /// </summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsIconic(nint window);

    /// <summary>
    /// Gets a window's bounds.
    /// </summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowRect(nint window, out WindowsFullScreenMonitor.PixelBounds bounds);

    /// <summary>
    /// Gets a window's style.
    /// </summary>
    [LibraryImport("user32.dll")]
    internal static partial int GetWindowLongW(nint window, int index);

    /// <summary>
    /// Gets the thread and process that made a window.
    /// </summary>
    [LibraryImport("user32.dll")]
    internal static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    /// <summary>
    /// Gets the monitor a window is on.
    /// </summary>
    [LibraryImport("user32.dll")]
    internal static partial nint MonitorFromWindow(nint window, uint flags);

    /// <summary>
    /// Gets a monitor's bounds.
    /// </summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfoData info);

    /// <summary>
    /// Gets a window attribute of the desktop compositor; a negative result is an error.
    /// </summary>
    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint size);

    /// <summary>
    /// <c>MONITORINFO</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct MonitorInfoData
    {
        public uint Size;
        public WindowsFullScreenMonitor.PixelBounds Monitor;
        public WindowsFullScreenMonitor.PixelBounds WorkArea;
        public uint Flags;
    }

    /// <summary>
    /// <c>SYSTEM_POWER_STATUS</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    /// <summary>The current thread's ID.</summary>
    [LibraryImport("kernel32.dll")]
    internal static partial uint GetCurrentThreadId();

    /// <summary>Creates a window.</summary>
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint CreateWindowExW(
        uint extendedStyle, string className, string? name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    /// <summary>Destroys a window of this thread.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyWindow(nint window);

    /// <summary>Brings a window to the front, if Windows lets this process.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetForegroundWindow(nint window);

    /// <summary>Waits for the thread's next message; 0 for the last one.</summary>
    [LibraryImport("user32.dll")]
    internal static partial int GetMessageW(out Message message, nint window, uint first, uint last);

    /// <summary>Passes a message to its window.</summary>
    [LibraryImport("user32.dll")]
    internal static partial nint DispatchMessageW(in Message message);

    /// <summary>Sends a message to a thread.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool PostThreadMessageW(uint threadId, uint message, nint wordParameter, nint longParameter);

    /// <summary>
    /// Offers a COM class of this process to Windows.
    /// </summary>
    [LibraryImport("ole32.dll")]
    internal static partial int CoRegisterClassObject(in Guid classId, nint factory, uint context, uint flags, out uint cookie);

    /// <summary>
    /// Takes back what <see cref="CoRegisterClassObject"/> offered.
    /// </summary>
    [LibraryImport("ole32.dll")]
    internal static partial int CoRevokeClassObject(uint cookie);

    /// <summary>
    /// Finds the program file of a process, also of one with more rights than this one.
    /// </summary>
    /// <param name="processId">The process.</param>
    /// <returns>The full path, or <see langword="null"/> when the process is gone or Windows refuses.</returns>
    internal static string? ProcessImagePath(int processId)
    {
        const uint queryLimitedInformation = 0x1000;
        const int longestPath = 32767;
        var process = OpenProcess(queryLimitedInformation, false, (uint)processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            var buffer = new char[longestPath];
            var length = (uint)buffer.Length;
            fixed (char* path = buffer)
            {
                return QueryFullProcessImageNameW(process, 0, path, ref length) ? new string(path, 0, (int)length) : null;
            }
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(nint process, uint flags, char* path, ref uint length);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary><c>MSG</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Message
    {
        public nint Window;
        public uint Id;
        public nint WordParameter;
        public nint LongParameter;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    /// <summary>
    /// <c>LASTINPUTINFO</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }
}
