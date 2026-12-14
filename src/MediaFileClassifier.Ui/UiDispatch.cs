using Avalonia.Threading;

namespace MediaFileClassifier.Ui;

/// <summary>
/// Posts work to the UI thread from handlers of events raised on other threads (a library session, folder status,
/// background runners). Unlike <see cref="Dispatcher.Post(Action, DispatcherPriority)"/>, it doesn't throw when the UI
/// dispatcher was torn down, as at the end of a headless test, where Avalonia's <c>Post</c> throws a
/// <see cref="NullReferenceException"/>: on a thread pool thread that would end the process (MFC-1154, MFC-1164). The
/// work is dropped then, since the UI it would update is gone. Exceptions of the work itself still surface on the UI
/// thread as before.
/// </summary>
internal static class UiDispatch
{
    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread later, at the default priority.
    /// </summary>
    /// <param name="action">The work.</param>
    /// <returns><c>false</c> when the dispatcher is gone and the work was dropped.</returns>
    public static bool Post(Action action) => Post(action, DispatcherPriority.Default);

    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread later.
    /// </summary>
    /// <param name="action">The work.</param>
    /// <param name="priority">The dispatcher priority.</param>
    /// <returns><c>false</c> when the dispatcher is gone and the work was dropped.</returns>
    public static bool Post(Action action, DispatcherPriority priority) =>
        Post(action, priority, static (work, at) => Dispatcher.UIThread.Post(work, at));

    /// <summary>
    /// Posts through <paramref name="post"/>: for tests that stand in for a torn-down dispatcher.
    /// </summary>
    /// <param name="action">The work.</param>
    /// <param name="priority">The dispatcher priority.</param>
    /// <param name="post">Posts to the dispatcher.</param>
    /// <returns><c>false</c> when posting threw and the work was dropped.</returns>
    internal static bool Post(Action action, DispatcherPriority priority, Action<Action, DispatcherPriority> post)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(post);
        try
        {
            post(action, priority);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The dispatcher is gone; there's no UI left to update.
            return false;
        }
    }
}
