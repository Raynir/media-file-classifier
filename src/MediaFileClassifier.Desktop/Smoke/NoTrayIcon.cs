#if DEBUG
using MediaFileClassifier.Ui.Shell.Tray;

namespace MediaFileClassifier.Desktop.Smoke;

/// <summary>
/// A smoke run never goes to the system tray: its window must stay for the screenshots, and it must end (E05-S07).
/// </summary>
internal sealed class NoTrayIcon : ITrayIcon
{
    /// <inheritdoc />
    public event EventHandler? OpenRequested
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public event EventHandler? PauseRequested
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public event EventHandler? QuitWhenDoneRequested
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public event EventHandler? QuitRequested
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public bool IsAvailable => false;

    /// <inheritdoc />
    public bool Show(TrayContent content) => false;

    /// <inheritdoc />
    public void Hide()
    {
    }
}
#endif
