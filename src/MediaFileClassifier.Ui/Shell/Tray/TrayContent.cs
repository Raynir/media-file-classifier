namespace MediaFileClassifier.Ui.Shell.Tray;

/// <summary>
/// The mark on the tray icon. The marks differ in shape, not only in colour.
/// </summary>
public enum TrayBadge
{
    /// <summary>Nothing is left to do.</summary>
    None,

    /// <summary>Work runs.</summary>
    Working,

    /// <summary>Work remains, but it is paused or waits for the schedule.</summary>
    Paused,

    /// <summary>An error or a warning came while the window was hidden.</summary>
    Attention,
}

/// <summary>
/// What the tray icon and its menu show.
/// </summary>
/// <param name="Badge">The mark on the icon.</param>
/// <param name="ToolTip">The tooltip, which is also the icon's accessible name.</param>
/// <param name="Library">The open library's name, or <see langword="null"/> when none is open.</param>
/// <param name="Status">What the app does now.</param>
/// <param name="OpenLabel">The menu's Open.</param>
/// <param name="PauseLabel">The menu's Pause or Resume.</param>
/// <param name="CanPause">Whether there is something to pause or resume.</param>
/// <param name="QuitLabel">The menu's Quit.</param>
/// <param name="QuitWhenDoneLabel">The menu's Quit when the work is done, or <see langword="null"/> when the menu doesn't have it.</param>
/// <param name="QuitsWhenDone">Whether that is on.</param>
public sealed record TrayContent(
    TrayBadge Badge,
    string ToolTip,
    string? Library,
    string Status,
    string OpenLabel,
    string PauseLabel,
    bool CanPause,
    string QuitLabel,
    string? QuitWhenDoneLabel = null,
    bool QuitsWhenDone = false);
