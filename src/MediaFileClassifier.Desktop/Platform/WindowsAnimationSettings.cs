using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Windows' "Animation effects" setting (E14-S09-T03), read on every use, with its change heard through the main
/// window's <c>WM_SETTINGCHANGE</c>.
/// </summary>
internal sealed class WindowsAnimationSettings : IAnimationSettings
{
    private const uint SettingChangeMessage = 0x001A;

    private readonly Func<bool> read;
    private bool last;

    public WindowsAnimationSettings()
        : this(Read)
    {
    }

    internal WindowsAnimationSettings(Func<bool> read)
    {
        this.read = read;
        last = read();
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public bool AreAnimationsEnabled => read();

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

                // The setting may have changed between the first read and the hook.
                Refresh();
            }
        };
    }

    /// <summary>
    /// Handles a window message. Nothing is marked handled, so others see it too.
    /// </summary>
    internal nint OnWindowMessage(nint hWnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        // Windows sends the message for many settings, so only a changed value is reported.
        if (msg == SettingChangeMessage)
        {
            Refresh();
        }

        return 0;
    }

    // A failed read counts as on, the system's default.
    private static bool Read() => !NativeMethods.GetClientAreaAnimation(NativeMethods.ClientAreaAnimation, 0, out var enabled, 0) || enabled != 0;

    private void Refresh()
    {
        var now = read();
        if (now != last)
        {
            last = now;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
