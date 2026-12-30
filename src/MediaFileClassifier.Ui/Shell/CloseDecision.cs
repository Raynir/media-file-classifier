using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.Ui.Shell;

/// <summary>
/// Why the app closes.
/// </summary>
public enum CloseReason
{
    /// <summary>The window's X button, Alt+F4 or the taskbar's Close. Only this one can lead to the tray by itself.</summary>
    Window,

    /// <summary>File ▸ Exit.</summary>
    Exit,

    /// <summary>Quit in the tray icon's menu.</summary>
    TrayQuit,

    /// <summary>An action the user confirmed already, such as an update restart or Remove app data.</summary>
    Confirmed,

    /// <summary>Windows shuts down, or the user signs out.</summary>
    SystemShutdown,
}

/// <summary>
/// What closing does next.
/// </summary>
public enum CloseAction
{
    /// <summary>Stops the work and quits.</summary>
    Quit,

    /// <summary>Asks whether to keep running, quit or stay (D1340).</summary>
    Ask,

    /// <summary>Asks whether to cancel the running backup and quit.</summary>
    AskAboutBackup,

    /// <summary>Hides the window to the system tray.</summary>
    Hide,
}

/// <summary>
/// What the app is doing when it closes.
/// </summary>
/// <param name="PendingItems">The unfinished items, also when they are paused or wait.</param>
/// <param name="IsBackupRunning">Whether a backup runs.</param>
/// <param name="IsRestoreRunning">Whether a restore runs.</param>
/// <param name="IsUndoRunning">Whether an undo runs.</param>
/// <param name="IsLibraryOpen">Whether a library is open.</param>
/// <param name="CanHide">Whether there is a tray to hide to.</param>
/// <param name="IsPaused">Whether all processing is paused. Only the question's text depends on it.</param>
public sealed record CloseState(
    int PendingItems = 0,
    bool IsBackupRunning = false,
    bool IsRestoreRunning = false,
    bool IsUndoRunning = false,
    bool IsLibraryOpen = true,
    bool CanHide = true,
    bool IsPaused = false)
{
    /// <summary>
    /// Gets a value indicating whether work remains.
    /// </summary>
    public bool HasWork => PendingItems > 0 || IsBackupRunning || IsRestoreRunning || IsUndoRunning;
}

/// <summary>
/// Decides what closing the app does (D1339, D1342). Unsaved edits have been dealt with before.
/// </summary>
public static class CloseDecision
{
    /// <summary>
    /// Decides.
    /// </summary>
    /// <param name="reason">Why the app closes.</param>
    /// <param name="setting">The setting "When I close the window".</param>
    /// <param name="state">What the app is doing.</param>
    /// <returns>What to do.</returns>
    public static CloseAction For(CloseReason reason, CloseWindowBehavior setting, CloseState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        // Whatever quits without the full question still asks before it cancels a backup.
        var quit = state.IsBackupRunning ? CloseAction.AskAboutBackup : CloseAction.Quit;
        var ask = state.HasWork ? CloseAction.Ask : CloseAction.Quit;
        return reason switch
        {
            CloseReason.SystemShutdown or CloseReason.Confirmed => CloseAction.Quit,
            CloseReason.TrayQuit => quit,
            _ when setting == CloseWindowBehavior.Ask => ask,
            CloseReason.Exit => quit,
            _ when setting == CloseWindowBehavior.Quit => quit,

            // Without a tray nothing would bring the window back, so this asks as Ask does.
            _ when !state.CanHide => ask,
            _ when state.HasWork => CloseAction.Hide,
            _ when setting == CloseWindowBehavior.AlwaysKeepRunning && state.IsLibraryOpen => CloseAction.Hide,
            _ => CloseAction.Quit,
        };
    }
}
