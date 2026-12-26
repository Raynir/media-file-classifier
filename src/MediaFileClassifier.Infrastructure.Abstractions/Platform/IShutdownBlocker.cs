namespace MediaFileClassifier.Infrastructure.Abstractions.Platform;

/// <summary>
/// Tells the system why the app holds up its shutdown (MFC-1214).
/// </summary>
public interface IShutdownBlocker
{
    /// <summary>
    /// Gives a window's reason for refusing to close. Use it on the UI thread.
    /// </summary>
    /// <param name="window">The handle of the window that refuses, or 0 when it has none.</param>
    /// <param name="reason">What the user reads.</param>
    /// <returns>Dispose it when the reason no longer applies.</returns>
    IDisposable Block(nint window, string reason);
}
