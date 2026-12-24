using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Reports user activity on Windows (E05-S06-T01): the time since the last input of the session is read on demand, and
/// the main window is told when the session is locked or unlocked and when the computer wakes. Waking counts as input,
/// because Windows counts the time asleep as time without input.
/// </summary>
/// <remarks>
/// An app started while the session is already locked sees it as unlocked until the next lock, so it only counts as
/// idle once there was no input for long enough.
/// </remarks>
/// <param name="logger">Logger.</param>
internal sealed partial class WindowsUserActivityMonitor(ILogger<WindowsUserActivityMonitor> logger) : IUserActivityMonitor
{
    /// <summary>
    /// <c>WM_WTSSESSION_CHANGE</c>.
    /// </summary>
    internal const uint SessionChangeMessage = 0x02B1;

    /// <summary>
    /// <c>WTS_SESSION_LOCK</c>.
    /// </summary>
    internal const int SessionLock = 7;

    /// <summary>
    /// <c>WTS_SESSION_UNLOCK</c>.
    /// </summary>
    internal const int SessionUnlock = 8;

    private readonly Lock gate = new();
    private bool locked;
    private uint? resumedAt;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <summary>
    /// Hooks the main window once the app has started, and asks Windows to tell it about the session's lock.
    /// </summary>
    /// <param name="lifetime">The desktop lifetime, whose main window is set by then.</param>
    public void Attach(IClassicDesktopStyleApplicationLifetime lifetime)
    {
        ArgumentNullException.ThrowIfNull(lifetime);

        lifetime.Startup += (_, _) =>
        {
            if (lifetime.MainWindow is not { } window || window.TryGetPlatformHandle()?.Handle is not { } handle || handle == 0)
            {
                return;
            }

            // Windows ends the registration with the window.
            Win32Properties.AddWndProcHookCallback(window, OnWindowMessage);
            if (!NativeMethods.WTSRegisterSessionNotification(handle, flags: 0))
            {
                LogNotRegistered(Marshal.GetLastPInvokeError());
            }
        };
    }

    /// <inheritdoc />
    public UserActivity Read()
    {
        var input = new NativeMethods.LastInputInfo { Size = (uint)Marshal.SizeOf<NativeMethods.LastInputInfo>() };
        var known = NativeMethods.GetLastInputInfo(ref input);
        var now = NativeMethods.GetTickCount();
        lock (gate)
        {
            // Unknown input counts as input just now, so processing doesn't speed up while the user may be there.
            return new UserActivity(known ? SinceInput(now, input.Time, resumedAt) : TimeSpan.Zero, locked);
        }
    }

    /// <summary>
    /// Calculates the time since the last input or wake-up from tick counts, which start again at 0 every 49.7 days.
    /// </summary>
    /// <param name="now">The current tick count.</param>
    /// <param name="input">The tick count of the last input.</param>
    /// <param name="resumed">The tick count of the last wake-up, if any.</param>
    /// <returns>The time since the later of the two.</returns>
    internal static TimeSpan SinceInput(uint now, uint input, uint? resumed)
    {
        var sinceInput = unchecked(now - input);
        var sinceResume = resumed is { } at ? unchecked(now - at) : uint.MaxValue;
        return TimeSpan.FromMilliseconds(Math.Min(sinceInput, sinceResume));
    }

    /// <summary>
    /// Handles a message of the main window.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="wParam">The session or power event.</param>
    internal void OnMessage(uint message, nint wParam)
    {
        lock (gate)
        {
            if (message == SessionChangeMessage && (wParam == SessionLock || wParam == SessionUnlock))
            {
                locked = wParam == SessionLock;
            }
            else if (message == WindowsPowerStatus.PowerBroadcastMessage && wParam == WindowsPowerStatus.ResumeAutomatic)
            {
                resumedAt = NativeMethods.GetTickCount();
            }
            else
            {
                return;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private nint OnWindowMessage(nint hWnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        OnMessage(msg, wParam);

        // Left unhandled, so the window and other hooks see the message too.
        return 0;
    }

    [LoggerMessage(LogLevel.Warning, "Couldn't listen for the session's lock (error {Error}); a locked computer counts as idle only after the idle time")]
    private partial void LogNotRegistered(int error);
}
