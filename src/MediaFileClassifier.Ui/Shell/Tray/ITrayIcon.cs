namespace MediaFileClassifier.Ui.Shell.Tray;

/// <summary>
/// The app's icon in the system tray (E05-S07). The platform head draws it; it only shows what it is given and says
/// what the user chose. Use it on the UI thread, where its events are raised too.
/// </summary>
public interface ITrayIcon
{
    /// <summary>Raised when the user clicks the icon or chooses Open in its menu.</summary>
    event EventHandler? OpenRequested;

    /// <summary>Raised when the user chooses Pause or Resume in the menu.</summary>
    event EventHandler? PauseRequested;

    /// <summary>Raised when the user chooses Quit in the menu.</summary>
    event EventHandler? QuitRequested;

    /// <summary>
    /// Raised when the user turns quitting when the work is done on or off in the menu.
    /// </summary>
    event EventHandler? QuitWhenDoneRequested;

    /// <summary>
    /// Gets whether the system can show the icon now. Without it a hidden window couldn't be brought back.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Shows the icon, or changes it when it shows already.
    /// </summary>
    /// <param name="content">What it shows.</param>
    /// <returns><see langword="false"/> when the icon can't be created.</returns>
    bool Show(TrayContent content);

    /// <summary>
    /// Takes the icon away.
    /// </summary>
    void Hide();
}
