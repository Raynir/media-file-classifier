using Avalonia.Controls;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Shell;

/// <summary>
/// Closing the main window while work is pending (D027, E05-S01-T07): asks first, unless the user chose
/// "Don't ask again", then stops the jobs cleanly before the window closes. The work resumes the next time the library
/// is opened (E05-S01-T05). A running undo is finished first, because half an undo can't be repeated (MFC-1214): a
/// dialog says so, and Windows is told why its shutdown waits.
/// </summary>
/// <param name="jobs">The job system.</param>
/// <param name="settings">Setting values, for the confirmation and "Don't ask again".</param>
/// <param name="processing">The processing setting definitions.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="logger">Logger.</param>
/// <param name="unsaved">Asks about staged changes before the window closes (E07-S12-T01).</param>
/// <param name="work">The running undos, or <see langword="null"/> for none.</param>
/// <param name="shutdownBlocker">Holds a Windows shutdown, or <see langword="null"/> where there is none.</param>
/// <param name="clock">The clock, or <see langword="null"/> for the system's.</param>
/// <param name="backups">The running backup, manual or automatic, which quitting cancels after asking.</param>
/// <param name="restores">A running restore, which the app waits for.</param>
public sealed partial class QuitGuard(
    IJobSystem jobs,
    ISettingsStore settings,
    ProcessingSettings processing,
    Localizer localizer,
    ILogger<QuitGuard> logger,
    UnsavedChangesGuard? unsaved = null,
    LibraryWorkRegistry? work = null,
    IShutdownBlocker? shutdownBlocker = null,
    TimeProvider? clock = null,
    LibraryBackupRunner? backups = null,
    RestoreActivity? restores = null)
{
    // A shorter undo closes the app without a dialog flashing up.
    private static readonly TimeSpan UndoDialogDelay = TimeSpan.FromMilliseconds(500);

    // As long as a library switch waits before it stops the jobs: an undo's writes can wait behind one long write of a job.
    private static readonly TimeSpan JobsStopDelay = TimeSpan.FromSeconds(2);

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private IDisposable? shutdownBlock;
    private bool closing;
    private bool readyToClose;
    private bool askBeforeQuitting = true;
    private TaskCompletionSource<bool>? exitOutcome;
    private bool exitDeferred;

    /// <summary>
    /// Guards a window's closing.
    /// </summary>
    /// <param name="window">The main window.</param>
    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        window.Closing += (_, e) =>
        {
            var undoing = !readyToClose && work is { HasRunningUndo: true };
            var restoring = !readyToClose && restores is { Finished.IsCompleted: false };
            var backingUp = !readyToClose && backups is { State: BackupRunState.Running };
            if (restoring)
            {
                shutdownBlock ??= shutdownBlocker?.Block(window.TryGetPlatformHandle()?.Handle ?? nint.Zero, localizer["QuitRestore_Reason"]);
            }

            if (undoing)
            {
                // Before this returns: Windows reads the reason as soon as the closing is refused.
                shutdownBlock ??= shutdownBlocker?.Block(window.TryGetPlatformHandle()?.Handle ?? nint.Zero, localizer["QuitUndo_Reason"]);
            }

            if (!readyToClose && unsaved is { HasUnsavedChanges: true })
            {
                // Staged changes come first. The window closes again once they are saved or dropped, and then the
                // jobs are dealt with below.
                e.Cancel = true;
                exitDeferred = true;
                _ = CloseWhenSavedAsync(window, unsaved);
                return;
            }

            if (readyToClose || (jobs.Current is null && !undoing && !restoring && !backingUp))
            {
                exitOutcome?.TrySetResult(true);
                return;
            }

            // Closing can't wait, so it's cancelled and the window is closed again once the jobs have stopped.
            e.Cancel = true;
            exitDeferred = true;
            if (!closing)
            {
                closing = true;
                _ = CloseWhenReadyAsync(window, e.CloseReason == WindowCloseReason.OSShutdown);
            }
        };
    }

    /// <summary>
    /// Makes the next quit stop the jobs without asking, for a quit the user has already confirmed, such as
    /// "Remove app data" (MFC-865).
    /// </summary>
    public void QuitWithoutAsking() => askBeforeQuitting = false;

    /// <summary>
    /// Quits without asking about pending jobs, for a quit the user has already confirmed, and reports whether the app
    /// is really closing. When the quit is cancelled instead (staged changes answered with Stay, or a window that
    /// refuses to close), the quit confirmation asks again from then on.
    /// </summary>
    /// <param name="tryShutdown">Starts the shutdown; returns <see langword="false"/> when it was cancelled or put off.</param>
    /// <returns><see langword="true"/> when the app is closing.</returns>
    public async Task<bool> QuitWithoutAskingAsync(Func<bool> tryShutdown)
    {
        ArgumentNullException.ThrowIfNull(tryShutdown);

        QuitWithoutAsking();
        var outcome = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        exitOutcome = outcome;
        exitDeferred = false;
        try
        {
            // A main window whose closing was put off (staged changes, stopping jobs) settles the outcome later.
            var quitting = tryShutdown() || ((exitDeferred || outcome.Task.IsCompleted) && await outcome.Task.ConfigureAwait(true));
            if (!quitting)
            {
                askBeforeQuitting = true;
            }

            return quitting;
        }
        finally
        {
            exitOutcome = null;
        }
    }

    /// <summary>
    /// Decides whether to quit, and if so waits for a running undo and stops the jobs.
    /// </summary>
    /// <param name="ask">Shows the confirmation and returns whether the user chose to quit.</param>
    /// <param name="whileUndoing">Shown while an undo is waited for; it gets the task that ends with the wait.</param>
    /// <param name="shuttingDown">Whether Windows is shutting down: with an undo running, the confirmation is skipped then,
    /// because it would hold the shutdown with nobody able to see it.</param>
    /// <param name="askAboutBackup">Asks whether to quit while a backup runs, which cancels it.</param>
    /// <returns><see langword="true"/> when the jobs are stopped and the app can close.</returns>
    public async Task<bool> ConfirmAndStopAsync(
        Func<QuitConfirmationViewModel, Task<bool>> ask,
        Func<Task, Task>? whileUndoing = null,
        bool shuttingDown = false,
        Func<Task<bool>>? askAboutBackup = null)
    {
        ArgumentNullException.ThrowIfNull(ask);

        // Before the first await: an undo that ends during it must not bring the confirmation up behind the shutdown screen.
        var skipConfirmation = shuttingDown && work is { HasRunningUndo: true };
        var pending = await jobs.CountPendingAsync().ConfigureAwait(true);
        if (askBeforeQuitting && !skipConfirmation && pending > 0 && settings.Get(processing.ConfirmQuitWhileProcessing))
        {
            var confirmation = new QuitConfirmationViewModel(pending, localizer);
            if (!await ask(confirmation).ConfigureAwait(true))
            {
                return false;
            }

            if (confirmation.DontAskAgain)
            {
                settings.SetValue(processing.ConfirmQuitWhileProcessing, false);
            }
        }

        // Windows doesn't wait for an answer while it shuts down.
        if (backups is not null)
        {
            if (backups.State == BackupRunState.Running
                && askBeforeQuitting && !shuttingDown && askAboutBackup is not null && !await askAboutBackup().ConfigureAwait(true))
            {
                return false;
            }

            // Also when none runs: no automatic backup starts while the rest is stopped.
            await backups.StopAsync().ConfigureAwait(true);
        }

        if (restores is not null)
        {
            await restores.Finished.ConfigureAwait(true);
        }

        await FinishUndosAsync(whileUndoing).ConfigureAwait(true);
        await jobs.StopAsync().ConfigureAwait(true);
        return true;
    }

    private static Task<bool> ShowDialogAsync(Window owner, QuitConfirmationViewModel confirmation, string title)
    {
        var dialog = new Window
        {
            Title = title,
            Content = confirmation,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        confirmation.Answered += (_, quit) => dialog.Close(quit);
        return dialog.ShowDialog<bool>(owner);
    }

    private async Task FinishUndosAsync(Func<Task, Task>? whileUndoing)
    {
        var undos = work?.FinishUndosAsync() ?? Task.CompletedTask;

        // Before the wait for the undos, whose writes would queue behind each part of a merge.
        await (work?.StopImportMergesAsync() ?? Task.CompletedTask).ConfigureAwait(true);
        if (undos.IsCompleted)
        {
            return;
        }

        var finishing = FinishAsync(undos);
        try
        {
            await (whileUndoing?.Invoke(finishing) ?? finishing).ConfigureAwait(true);
        }
        finally
        {
            // Whatever the dialog did, the undo ends before the app does.
            await undos.ConfigureAwait(true);
        }

        await finishing.ConfigureAwait(true);
    }

    private async Task FinishAsync(Task undos)
    {
        using var cancelDelay = new CancellationTokenSource();
        if (await Task.WhenAny(undos, Task.Delay(JobsStopDelay, clock, cancelDelay.Token)).ConfigureAwait(true) != undos)
        {
            try
            {
                await jobs.StopAsync().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                LogStopFailed(exception);
            }
        }

        await cancelDelay.CancelAsync().ConfigureAwait(true);
        await undos.ConfigureAwait(true);
    }

    private async Task ShowUndoDialogAsync(Window owner, Task finished)
    {
        using var cancelDelay = new CancellationTokenSource();
        if (await Task.WhenAny(finished, Task.Delay(UndoDialogDelay, clock, cancelDelay.Token)).ConfigureAwait(true) == finished)
        {
            await cancelDelay.CancelAsync().ConfigureAwait(true);
            return;
        }

        var dialog = new Window
        {
            Title = localizer["QuitUndo_Title"],
            Content = new QuitUndoViewModel(),
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var done = false;
        dialog.Closing += (_, e) => e.Cancel = !done;
        var shown = dialog.ShowDialog(owner);
        try
        {
            await finished.ConfigureAwait(true);
        }
        finally
        {
            done = true;
            dialog.Close();
            await shown.ConfigureAwait(true);
        }
    }

    private void ReleaseShutdownBlock()
    {
        shutdownBlock?.Dispose();
        shutdownBlock = null;
    }

    private async Task CloseWhenSavedAsync(Window window, UnsavedChangesGuard unsaved)
    {
        if (await unsaved.ConfirmLeaveAsync().ConfigureAwait(true))
        {
            window.Close();
        }
        else
        {
            ReleaseShutdownBlock();
            exitOutcome?.TrySetResult(false);
        }
    }

    private async Task CloseWhenReadyAsync(Window window, bool shuttingDown)
    {
        bool quit;
        try
        {
            quit = await ConfirmAndStopAsync(
                confirmation => ShowDialogAsync(window, confirmation, localizer["QuitConfirmation_Title"]),
                finished => ShowUndoDialogAsync(window, finished),
                shuttingDown,
                () => QuitBackupPrompt.ShowAsync(window, localizer)).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            // The app must still close; interrupted work is queued again when the library opens (E05-S01-T05).
            LogStopFailed(exception);

            // A restore is never cut off.
            if (restores is not null)
            {
                await restores.Finished.ConfigureAwait(true);
            }

            try
            {
                await FinishUndosAsync(finished => ShowUndoDialogAsync(window, finished)).ConfigureAwait(true);
            }
            catch (Exception dialogException)
            {
                // Only the dialog can fail here; the undo has ended.
                LogStopFailed(dialogException);
            }

            quit = true;
        }

        closing = false;
        ReleaseShutdownBlock();
        if (quit)
        {
            readyToClose = true;
            window.Close();
        }
        else
        {
            exitOutcome?.TrySetResult(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The jobs couldn't be stopped before quitting")]
    private partial void LogStopFailed(Exception exception);
}
