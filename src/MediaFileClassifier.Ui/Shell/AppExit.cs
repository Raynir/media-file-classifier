using MediaFileClassifier.Ui.Editing;

namespace MediaFileClassifier.Ui.Shell;

/// <summary>
/// Closes the app for an action the user has already confirmed, such as "Remove app data" (MFC-865). Tests replace it.
/// </summary>
public interface IAppExit
{
    /// <summary>
    /// Asks about staged changes, as leaving an item does, before the app closes.
    /// </summary>
    /// <returns><see langword="false"/> if the user chose to stay.</returns>
    Task<bool> ConfirmLeaveAsync();

    /// <summary>
    /// Closes the app through its normal exit path: the jobs are stopped cleanly, without the quit confirmation.
    /// </summary>
    /// <returns><see langword="false"/> if the exit was cancelled after all and the app keeps running.</returns>
    Task<bool> ExitAsync();
}

/// <summary>
/// Closes the desktop app through <see cref="QuitGuard"/> and the window's normal closing.
/// </summary>
/// <param name="quitGuard">Stops the jobs when the main window closes.</param>
/// <param name="unsaved">Asks about staged changes, or <see langword="null"/> when there are none to ask about.</param>
public sealed class AppExit(QuitGuard quitGuard, UnsavedChangesGuard? unsaved = null) : IAppExit
{
    /// <inheritdoc />
    public Task<bool> ConfirmLeaveAsync() => unsaved?.ConfirmLeaveAsync() ?? Task.FromResult(true);

    /// <inheritdoc />
    public Task<bool> ExitAsync() => quitGuard.QuitWithoutAskingAsync(ShellCommands.TryExitApp);
}
