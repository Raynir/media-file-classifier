using Avalonia.Controls;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Shell.Tray;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Shell;

/// <summary>
/// Closing the main window: hides it to the system tray, asks, or quits, as <see cref="CloseDecision"/> says (D1339).
/// Before it quits it stops the jobs cleanly. The work resumes the next time the library
/// is opened (E05-S01-T05). A running undo is finished first, because half an undo can't be repeated (MFC-1214): a
/// dialog says so, and Windows is told why its shutdown waits.
/// </summary>
/// <param name="jobs">The job system.</param>
/// <param name="settings">Setting values, for what closing the window does.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="logger">Logger.</param>
/// <param name="unsaved">Asks about staged changes before the window closes (E07-S12-T01).</param>
/// <param name="work">The running undos, or <see langword="null"/> for none.</param>
/// <param name="shutdownBlocker">Holds a Windows shutdown, or <see langword="null"/> where there is none.</param>
/// <param name="clock">The clock, or <see langword="null"/> for the system's.</param>
/// <param name="backups">The running backup, manual or automatic, which quitting cancels after asking.</param>
/// <param name="restores">A running restore, which the app waits for.</param>
/// <param name="tray">Hides the window, or <see langword="null"/> where there is no tray.</param>
/// <param name="batcher">Holds imported items for a moment before they become a job.</param>
public sealed partial class QuitGuard(
    IJobSystem jobs,
    ISettingsStore settings,
    Localizer localizer,
    ILogger<QuitGuard> logger,
    UnsavedChangesGuard? unsaved = null,
    LibraryWorkRegistry? work = null,
    IShutdownBlocker? shutdownBlocker = null,
    TimeProvider? clock = null,
    LibraryBackupRunner? backups = null,
    RestoreActivity? restores = null,
    WindowTray? tray = null,
    AutoAnalyzeBatcher? batcher = null)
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

    // Why the closing that goes on began: closing the window again after a question would look like the user's X.
    private CloseReason? ongoing;

    // Windows shuts down, also when it does so while a question is open.
    private bool systemShutdown;
    private Action? closeQuestion;
    private TaskCompletionSource<bool>? exitOutcome;
    private bool exitDeferred;

    /// <summary>
    /// Guards a window's closing.
    /// </summary>
    /// <param name="window">The main window.</param>
    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (tray is not null)
        {
            tray.Attach(window);
            tray.QuitRequested += (_, _) => CloseAgain(window, CloseReason.TrayQuit);
        }

        window.Closing += (_, e) =>
        {
            if (readyToClose)
            {
                exitOutcome?.TrySetResult(true);
                return;
            }

            if (e.CloseReason == WindowCloseReason.OSShutdown)
            {
                systemShutdown = true;
            }

            var reason = ongoing ?? ReasonOf(e.CloseReason);
            var undoing = work is { HasRunningUndo: true };
            var restoring = restores is { Finished.IsCompleted: false };
            var backingUp = backups is { State: BackupRunState.Running };
            if (systemShutdown && (closing || undoing || restoring || backingUp || jobs.Current is not null))
            {
                // Windows ends an app that refuses the shutdown without a visible window, also while it stops its jobs.
                tray?.Show();
            }

            if (restoring)
            {
                shutdownBlock ??= shutdownBlocker?.Block(window.TryGetPlatformHandle()?.Handle ?? nint.Zero, localizer["QuitRestore_Reason"]);
            }

            if (undoing)
            {
                // Before this returns: Windows reads the reason as soon as the closing is refused.
                shutdownBlock ??= shutdownBlocker?.Block(window.TryGetPlatformHandle()?.Handle ?? nint.Zero, localizer["QuitUndo_Reason"]);
            }

            if (closing)
            {
                e.Cancel = true;
                exitDeferred = true;
                if (systemShutdown)
                {
                    // Nobody can answer behind the shutdown screen.
                    closeQuestion?.Invoke();
                }

                return;
            }

            if (unsaved is { HasUnsavedChanges: true })
            {
                // Staged changes come first, also before hiding. The window closes again once they are saved or
                // dropped, and then the rest is dealt with below.
                e.Cancel = true;
                exitDeferred = true;
                _ = CloseWhenSavedAsync(window, unsaved, reason);
                return;
            }

            if (jobs.Current is null && !undoing && !restoring && !backingUp)
            {
                exitOutcome?.TrySetResult(true);
                return;
            }

            // Closing can't wait, so it's cancelled and the window is closed again once the jobs have stopped.
            e.Cancel = true;
            exitDeferred = true;
            closing = true;
            _ = CloseWhenReadyAsync(window, reason);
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
    /// Decides what closing does. To quit, it waits for a running undo and stops the jobs; otherwise the window stays
    /// or hides.
    /// </summary>
    /// <param name="ask">Asks whether to keep running, quit or stay.</param>
    /// <param name="whileUndoing">Shown while an undo is waited for; it gets the task that ends with the wait.</param>
    /// <param name="reason">Why the app closes.</param>
    /// <param name="askAboutBackup">Asks whether to quit while a backup runs, which cancels it.</param>
    /// <returns><see langword="true"/> when the jobs are stopped and the app can close.</returns>
    public async Task<bool> ConfirmAndStopAsync(
        Func<CloseQuestionViewModel, Task<CloseAnswer>> ask,
        Func<Task, Task>? whileUndoing = null,
        CloseReason reason = CloseReason.Window,
        Func<Task<bool>>? askAboutBackup = null)
    {
        ArgumentNullException.ThrowIfNull(ask);

        // Before the wait for the count: a second start must not bring back a window that closes a moment later.
        tray?.IsQuitting = reason == CloseReason.TrayQuit;
        var pending = await jobs.CountPendingAsync().ConfigureAwait(true)
            + (jobs.Current is { } scheduler ? batcher?.CountHeld(scheduler.Library) ?? 0 : 0);
        if (!await DecideToQuitAsync(ask, reason, pending, askAboutBackup).ConfigureAwait(true))
        {
            tray?.IsQuitting = false;
            return false;
        }

        tray?.IsQuitting = true;

        if (backups is not null)
        {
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

    private static CloseReason ReasonOf(WindowCloseReason reason) => reason switch
    {
        WindowCloseReason.OSShutdown => CloseReason.SystemShutdown,
        WindowCloseReason.ApplicationShutdown => CloseReason.Exit,
        _ => CloseReason.Window,
    };

    // Whether to quit. When not, the window stays, or it is hidden already.
    private async Task<bool> DecideToQuitAsync(
        Func<CloseQuestionViewModel, Task<CloseAnswer>> ask, CloseReason reason, int pending, Func<Task<bool>>? askAboutBackup)
    {
        var canHide = tray is { CanHide: true };
        while (true)
        {
            var remember = false;
            var state = new CloseState(
                pending,
                backups is { State: BackupRunState.Running },
                restores is { Finished.IsCompleted: false },
                work is { HasRunningUndo: true },
                jobs.Current is not null,
                canHide,
                jobs.Current is { IsPaused: true });
            var why = systemShutdown ? CloseReason.SystemShutdown : askBeforeQuitting ? reason : CloseReason.Confirmed;
            var action = CloseDecision.For(why, settings.Get(KnownSettings.CloseWindow), state);
            if (action == CloseAction.Quit)
            {
                return true;
            }

            if (action == CloseAction.AskAboutBackup)
            {
                return askAboutBackup is null || await askAboutBackup().ConfigureAwait(true) || systemShutdown;
            }

            if (action == CloseAction.Ask)
            {
                var asked = new CloseQuestionViewModel(state, localizer);
                var answer = await ask(asked).ConfigureAwait(true);
                if (systemShutdown)
                {
                    return true;
                }

                if (answer == CloseAnswer.Cancel)
                {
                    return false;
                }

                if (answer == CloseAnswer.Quit)
                {
                    if (asked.RememberChoice)
                    {
                        Remember(CloseWindowBehavior.Quit);
                    }

                    // One that began behind the question wasn't in it.
                    return state.IsBackupRunning || backups is not { State: BackupRunState.Running }
                        || askAboutBackup is null || await askAboutBackup().ConfigureAwait(true) || systemShutdown;
                }

                remember = asked.RememberChoice;
            }

            if (tray?.TryHide() is HideResult.Hidden or HideResult.Refused)
            {
                if (remember && tray.HiddenSince is not null)
                {
                    Remember(CloseWindowBehavior.KeepRunningWhileWorkRemains);
                }

                return false;
            }

            // The icon couldn't be created after all: decide again without it.
            canHide = false;
        }
    }

    // The answer holds this time also when the settings file can't be written.
    private void Remember(CloseWindowBehavior behavior)
    {
        try
        {
            settings.SetValue(KnownSettings.CloseWindow, behavior);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogNotRemembered(exception);
        }
    }

    private async Task<CloseAnswer> ShowQuestionAsync(Window owner, CloseQuestionViewModel asked)
    {
        // Another program can close the hidden window, and a question needs its owner.
        tray?.Show();
        var dialog = new Window
        {
            Title = localizer["CloseQuestion_Title"],
            Content = asked,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        asked.Answered += (_, answer) => dialog.Close(answer);
        closeQuestion = () => dialog.Close(CloseAnswer.Quit);
        try
        {
            return await dialog.ShowDialog<CloseAnswer>(owner).ConfigureAwait(true);
        }
        finally
        {
            closeQuestion = null;
        }
    }

    private async Task<bool> AskAboutBackupAsync(Window owner)
    {
        // The tray's Quit leads here while the window is hidden, and a question needs its owner.
        tray?.Show();
        try
        {
            return await QuitBackupPrompt.ShowAsync(owner, localizer, dialog => closeQuestion = () => dialog.Close(false)).ConfigureAwait(true);
        }
        finally
        {
            closeQuestion = null;
        }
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

        // The dialog needs its owner, which the tray's Quit leaves hidden.
        tray?.Show();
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

    private async Task CloseWhenSavedAsync(Window window, UnsavedChangesGuard unsaved, CloseReason reason)
    {
        if (await unsaved.ConfirmLeaveAsync().ConfigureAwait(true))
        {
            CloseAgain(window, reason);
        }
        else
        {
            systemShutdown = false;
            ReleaseShutdownBlock();
            exitOutcome?.TrySetResult(false);
        }
    }

    private async Task CloseWhenReadyAsync(Window window, CloseReason reason)
    {
        bool quit;
        try
        {
            quit = await ConfirmAndStopAsync(
                asked => ShowQuestionAsync(window, asked),
                finished => ShowUndoDialogAsync(window, finished),
                reason,
                () => AskAboutBackupAsync(window)).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            // The app must still close; interrupted work is queued again when the library opens (E05-S01-T05).
            LogStopFailed(exception);
            tray?.IsQuitting = true;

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
            systemShutdown = false;
            exitOutcome?.TrySetResult(false);
        }
    }

    private void CloseAgain(Window window, CloseReason reason)
    {
        ongoing = reason;
        try
        {
            window.Close();
        }
        finally
        {
            ongoing = null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The answer to the closing question couldn't be saved as the setting")]
    private partial void LogNotRemembered(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The jobs couldn't be stopped before quitting")]
    private partial void LogStopFailed(Exception exception);
}
