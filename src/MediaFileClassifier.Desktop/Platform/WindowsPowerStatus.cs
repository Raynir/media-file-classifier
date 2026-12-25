using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Reports the power source on Windows (E05-S06-T01). The source is read on demand, and <c>WM_POWERBROADCAST</c>, which
/// Windows sends to every top-level window, tells when to read it again: on a power status change and after sleep,
/// during which the computer may have been plugged in or unplugged.
/// </summary>
internal sealed class WindowsPowerStatus : IPowerStatus
{
    /// <summary>
    /// <c>WM_POWERBROADCAST</c>.
    /// </summary>
    internal const uint PowerBroadcastMessage = 0x0218;

    /// <summary>
    /// <c>PBT_APMRESUMEAUTOMATIC</c>, sent after every wake from sleep.
    /// </summary>
    internal const int ResumeAutomatic = 0x0012;

    /// <summary>
    /// <c>PBT_APMPOWERSTATUSCHANGE</c>.
    /// </summary>
    internal const int PowerStatusChange = 0x000A;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public event EventHandler? Resumed;

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <inheritdoc />
    public PowerSource Source => NativeMethods.GetSystemPowerStatus(out var status) ? ToSource(status.AcLineStatus) : PowerSource.Unknown;

    /// <inheritdoc />
    public bool HasBattery => NativeMethods.GetSystemPowerStatus(out var status) && ToHasBattery(status.BatteryFlag);

    /// <summary>
    /// Hooks the main window once the app has started.
    /// </summary>
    /// <param name="lifetime">The desktop lifetime, whose main window is set by then.</param>
    public void Attach(IClassicDesktopStyleApplicationLifetime lifetime)
    {
        ArgumentNullException.ThrowIfNull(lifetime);

        lifetime.Startup += (_, _) =>
        {
            if (lifetime.MainWindow is { } window)
            {
                Win32Properties.AddWndProcHookCallback(window, OnWindowMessage);

                // The source may have changed between the first read and the hook.
                Changed?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    /// <summary>
    /// Translates <c>SYSTEM_POWER_STATUS.ACLineStatus</c>. A desktop PC without a battery reports 1.
    /// </summary>
    /// <param name="acLineStatus">0 is offline, 1 is online, 255 is unknown.</param>
    /// <returns>The power source.</returns>
    internal static PowerSource ToSource(byte acLineStatus) => acLineStatus switch
    {
        0 => PowerSource.Battery,
        1 => PowerSource.Mains,
        _ => PowerSource.Unknown,
    };

    /// <summary>
    /// Translates <c>SYSTEM_POWER_STATUS.BatteryFlag</c>.
    /// </summary>
    /// <param name="batteryFlag">Bits for the charge; 128 is no battery, 255 is unknown.</param>
    /// <returns>Whether there's a battery; <see langword="false"/> when that's unknown.</returns>
    internal static bool ToHasBattery(byte batteryFlag) => (batteryFlag & 128) == 0;

    /// <summary>
    /// Handles a message of the main window.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="wParam">The power event, for <c>WM_POWERBROADCAST</c>.</param>
    internal void OnMessage(uint message, nint wParam)
    {
        if (message == PowerBroadcastMessage && wParam == ResumeAutomatic)
        {
            Resumed?.Invoke(this, EventArgs.Empty);
        }

        if (message == PowerBroadcastMessage && (wParam == PowerStatusChange || wParam == ResumeAutomatic))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private nint OnWindowMessage(nint hWnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        OnMessage(msg, wParam);

        // Left unhandled, so the window and other hooks see the message too.
        return 0;
    }
}
