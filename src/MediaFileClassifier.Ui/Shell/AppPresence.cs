using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Shell.Tray;

namespace MediaFileClassifier.Ui.Shell;

/// <summary>
/// Whether the user is looking at the app (E15-S03).
/// </summary>
public enum AppPresenceState
{
    /// <summary>One of the app's windows is active.</summary>
    InFront,

    /// <summary>The window is open or minimized, but another program is active.</summary>
    InBackground,

    /// <summary>The window is hidden in the system tray.</summary>
    Hidden,
}

/// <summary>
/// Knows whether the app is in front, and brings it there. Use it on the UI thread.
/// </summary>
public interface IAppPresence
{
    /// <summary>
    /// Raised when one of the app's windows became the active one, also when another of them was before.
    /// </summary>
    event EventHandler? Activated;

    /// <summary>
    /// Gets whether the user is looking at the app.
    /// </summary>
    AppPresenceState State { get; }

    /// <summary>
    /// Shows the main window if it is hidden or minimized, and activates the app.
    /// </summary>
    void BringToFront();

    /// <summary>
    /// Waits until no modal dialog is open.
    /// </summary>
    /// <returns>A task that completes at once when there is none.</returns>
    Task WhenNoDialogAsync();
}

/// <summary>
/// The <see cref="IAppPresence"/> of the app's windows. Without a main window, as on Android, the app is always in front.
/// </summary>
public sealed class WindowPresence : IAppPresence, IDisposable
{
    private Window? main;
    private WindowTray? tray;
    private WindowState restored = WindowState.Normal;
    private IDisposable? activations;

    /// <inheritdoc />
    public event EventHandler? Activated;

    /// <inheritdoc />
    public AppPresenceState State =>
        main is null ? AppPresenceState.InFront
        : tray?.HiddenSince is not null ? AppPresenceState.Hidden
        : Windows().Any(window => window.IsActive) ? AppPresenceState.InFront
        : AppPresenceState.InBackground;

    /// <summary>
    /// Says which window is the main one.
    /// </summary>
    /// <param name="window">The main window.</param>
    /// <param name="windowTray">Hides and shows it. Not in the constructor: the tray needs the notifications, which need this.</param>
    public void Attach(Window window, WindowTray windowTray)
    {
        ArgumentNullException.ThrowIfNull(window);

        main = window;
        tray = windowTray;
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty)
            {
                RememberState();
            }
        };
        RememberState();
        activations?.Dispose();
        activations = WindowBase.IsActiveProperty.Changed.AddClassHandler<Window>((changed, e) =>
        {
            if (e.NewValue is true && Windows().Contains(changed))
            {
                Activated?.Invoke(this, EventArgs.Empty);
            }
        });
        window.Closed += (_, _) => Dispose();
    }

    /// <inheritdoc />
    public void BringToFront()
    {
        if (main is null)
        {
            return;
        }

        if (tray is { HiddenSince: not null })
        {
            tray.Show();
            return;
        }

        if (main.WindowState == WindowState.Minimized)
        {
            main.WindowState = restored;
        }

        // A modal dialog takes the focus: its owner can't.
        (Windows().LastOrDefault(IsOpenDialog) ?? main).Activate();
    }

    /// <inheritdoc />
    public async Task WhenNoDialogAsync()
    {
        while (Windows().FirstOrDefault(IsOpenDialog) is { } dialog)
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Closed += (_, _) => closed.TrySetResult();
            await closed.Task.ConfigureAwait(true);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        activations?.Dispose();
        activations = null;
    }

    private static bool IsOpenDialog(Window window) => window is { IsDialog: true, IsVisible: true };

    private static IEnumerable<Window> WithOwned(Window window) => window.OwnedWindows.SelectMany(WithOwned).Prepend(window);

    private List<Window> Windows()
    {
        var open = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows ?? [];
        return [.. (main is null ? open : WithOwned(main).Concat(open)).Distinct()];
    }

    private void RememberState()
    {
        if (main is { WindowState: not WindowState.Minimized } window)
        {
            restored = window.WindowState;
        }
    }
}
