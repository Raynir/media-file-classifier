using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Views.Libraries;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediatR;

namespace MediaFileClassifier.Ui.Libraries;

/// <summary>
/// Opens libraries from the UI (E02-S02): shows a modal progress window while a migration runs, offers to restore
/// the backup when it fails, and reports other failures on the welcome screen.
/// </summary>
/// <param name="sender">Sends the library commands.</param>
/// <param name="platform">Folder picker.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="guard">Asks before another library replaces the open one (E07-S12-T01, E02-S08-T02).</param>
/// <param name="notices">Says what continues later and what waits after a switch, or <see langword="null"/> for no toasts.</param>
public sealed class LibraryOpener(ISender sender, IPlatformServices platform, Localizer localizer, LeaveLibraryGuard? guard = null, LibrarySwitchNotices? notices = null)
{
    private int attempts;
    private TaskCompletionSource? attemptsEnded;

    /// <summary>
    /// Raised with a message when a library couldn't be opened; the welcome screen shows it.
    /// </summary>
    public event EventHandler<string>? Failed;

    /// <summary>
    /// Raised when <see cref="IsOpening"/> changes.
    /// </summary>
    public event EventHandler? IsOpeningChanged;

    /// <summary>
    /// Gets a value indicating whether a library is being opened. Another open waits for it to end (MFC-1162).
    /// </summary>
    public bool IsOpening { get; private set; }

    /// <summary>
    /// Gets the folder name, without its extension, of the library that is opening, or <see langword="null"/> for none or
    /// for the last library at startup.
    /// </summary>
    public string? OpeningName { get; private set; }

    /// <summary>
    /// Gets or sets how the user is asked to restore a backup after a failed migration. Tests replace it.
    /// </summary>
    public Func<string, Task<bool>> ConfirmRestore { get; set; } = ShowRestoreDialogAsync;

    /// <summary>
    /// Asks for a library folder and opens it.
    /// </summary>
    /// <returns>A task that completes when the library is open, or the attempt failed.</returns>
    public async Task PickAndOpenAsync()
    {
        if (!IsOpening && await platform.PickFolderAsync(localizer.Get("OpenLibrary_Pick")) is { } folder)
        {
            await OpenAsync(folder.Id);
        }
    }

    /// <summary>
    /// Opens a library.
    /// </summary>
    /// <param name="libraryDirectory">The <c>&lt;name&gt;.mfc</c> folder.</param>
    /// <returns>A task that completes when the library is open, or the attempt failed.</returns>
    public async Task<OpenLibraryResult?> OpenAsync(string libraryDirectory)
    {
        if (attempts++ == 0)
        {
            attemptsEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        try
        {
            return await LeaveAndOpenAsync(libraryDirectory);
        }
        finally
        {
            if (--attempts == 0)
            {
                attemptsEnded?.SetResult();
            }
        }
    }

    /// <summary>
    /// Waits for the calls of <see cref="OpenAsync"/> under way. <see cref="IsOpening"/> isn't set yet while one asks
    /// whether the open library may be left, and the answer may still replace it.
    /// </summary>
    /// <returns>A task that completes when none is left.</returns>
    public async Task WhenAttemptsEndAsync()
    {
        // Another one can start before this resumes.
        while (attempts > 0)
        {
            await attemptsEnded!.Task;
        }
    }

    private async Task<OpenLibraryResult?> LeaveAndOpenAsync(string libraryDirectory)
    {
        if (IsOpening || !await CanLeaveAsync() || IsOpening)
        {
            return null;
        }

        OpeningName = NameOf(libraryDirectory);
        SetOpening(true);
        try
        {
            using var progress = new MigrationProgress();
            var result = await sender.Send(new OpenLibraryCommand(libraryDirectory, progress));
            await HandleAsync(result);
            return result;
        }
        finally
        {
            SetOpening(false);
        }
    }

    /// <summary>
    /// Reopens the last library on startup, if the setting allows.
    /// </summary>
    /// <returns>A task that completes when the library is open, or the attempt failed.</returns>
    public async Task OpenLastAsync()
    {
        if (IsOpening)
        {
            return;
        }

        SetOpening(true);
        try
        {
            using var progress = new MigrationProgress();
            if (await sender.Send(new OpenLastLibraryCommand(progress)) is { } result)
            {
                await HandleAsync(result);
            }
        }
        finally
        {
            SetOpening(false);
        }
    }

    private void SetOpening(bool value)
    {
        IsOpening = value;
        OpeningName = value ? OpeningName : null;
        IsOpeningChanged?.Invoke(this, EventArgs.Empty);
    }

    // Switching library drops what the editor holds and stops work that can't continue later, so both are asked about.
    private Task<bool> CanLeaveAsync() => guard?.ConfirmLeaveAsync() ?? Task.FromResult(true);

    private static async Task<bool> ShowRestoreDialogAsync(string message)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return false;
        }

        return await new LibraryMessageWindow(message, Localizer.Current.Get("MigrationFailed_Restore"), Localizer.Current.Get("MigrationFailed_Keep"))
            .ShowDialogOnceVisibleAsync<bool>(owner);
    }

    private async Task HandleAsync(OpenLibraryResult result)
    {
        if (result.Succeeded)
        {
            notices?.Opened(result.Left, result.WaitingImport);
            return;
        }

        var name = NameOf(result.LibraryDirectory);
        if (result is { Error: LibraryOpenError.MigrationFailed, BackupPath: { } backup }
            && await ConfirmRestore(localizer.Format("MigrationFailed_Question", name)))
        {
            var restored = await sender.Send(new RestoreLibraryBackupCommand(result.LibraryDirectory, backup));
            Failed?.Invoke(this, localizer.Format(restored ? "MigrationFailed_Restored" : "MigrationFailed_RestoreFailed", name));
            return;
        }

        Failed?.Invoke(this, localizer.Format("OpenLibrary_Failed", name, localizer.Get("LibraryOpenError_" + result.Error)));
    }

    private static string NameOf(string libraryDirectory) =>
        Path.GetFileNameWithoutExtension(Path.TrimEndingDirectorySeparator(libraryDirectory));

    /// <summary>
    /// Shows the modal "Updating library" window from the first migration report until disposed.
    /// </summary>
    private sealed class MigrationProgress : IProgress<LibraryOpenStage>, IDisposable
    {
        private Window? window;

        public void Report(LibraryOpenStage value) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (window is null && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { IsVisible: true } owner })
            {
                window = new LibraryProgressWindow();
                _ = window.ShowDialog(owner);
            }
        });

        public void Dispose() => Avalonia.Threading.Dispatcher.UIThread.Post(() => window?.Close());
    }
}
