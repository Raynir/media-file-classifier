using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Shell;

/// <summary>
/// Tells the system why the app holds up its shutdown (MFC-1214).
/// </summary>
public interface IShutdownBlocker
{
    /// <summary>
    /// Gives a window's reason for refusing to close. Use it on the UI thread.
    /// </summary>
    /// <param name="window">The window that refuses.</param>
    /// <param name="reason">What the user reads.</param>
    /// <returns>Dispose it when the reason no longer applies.</returns>
    IDisposable Block(Window window, string reason);
}
