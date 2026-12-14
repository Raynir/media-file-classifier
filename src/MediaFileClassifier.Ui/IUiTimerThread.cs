namespace MediaFileClassifier.Ui;

/// <summary>
/// The UI thread a <see cref="UiTimer"/> raises its ticks on: Avalonia's dispatcher in the app, a fake in tests
/// (MFC-1154).
/// </summary>
internal interface IUiTimerThread
{
    /// <summary>
    /// Checks whether the caller runs on the UI thread.
    /// </summary>
    /// <returns><c>true</c> on the UI thread.</returns>
    bool CheckAccess();

    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread later, at background priority.
    /// </summary>
    /// <param name="action">The action.</param>
    void Post(Action action);
}
