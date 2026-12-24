using System.Runtime.InteropServices;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Windows functions used by <see cref="WindowsKeyboardLayout"/>, <see cref="WindowsPowerStatus"/>,
/// <see cref="WindowsUserActivityMonitor"/> and the <c>--benchmark</c> console output.
/// </summary>
internal static unsafe partial class NativeMethods
{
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
