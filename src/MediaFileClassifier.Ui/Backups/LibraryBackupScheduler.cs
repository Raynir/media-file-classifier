using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// Starts the open library's automatic backups when they're due (MFC-368). It looks once a minute; when a backup may
/// start is decided by <see cref="AutomaticBackupTiming"/>, and <see cref="LibraryBackupRunner"/> makes it. Use it on the
/// UI thread.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="runner">Makes the backups, one at a time with the manual ones.</param>
/// <param name="settings">The library's backup choices.</param>
/// <param name="sender">Looks for the backup folder's drive.</param>
/// <param name="clock">Clock.</param>
/// <param name="restores">The running restore, which a backup waits for.</param>
/// <param name="choice">The open restore window, which a backup waits for.</param>
/// <param name="post">Posts to the UI thread; tests replace it.</param>
/// <param name="logger">Logger.</param>
public sealed partial class LibraryBackupScheduler(
    ILibrarySession session,
    LibraryBackupRunner runner,
    LibraryBackupSettings settings,
    ISender sender,
    TimeProvider clock,
    RestoreActivity? restores = null,
    RestoreChoice? choice = null,
    Action<Action>? post = null,
    ILogger<LibraryBackupScheduler>? logger = null) : IDisposable
{
    /// <summary>
    /// How often it looks.
    /// </summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);

    private readonly Action<Action> post = post ?? (action => UiDispatch.Post(action));
    private readonly ILogger log = logger ?? NullLogger<LibraryBackupScheduler>.Instance;
    private readonly AutomaticBackupTiming timing = new(clock);
    private readonly UiTimer timer = new(clock, CheckInterval);
    private IOpenLibrary? opened;
    private (AutomaticBackupOptions Options, string Folder)? choices;
    private bool checkingDrive;
    private bool started;
    private bool disposed;

    /// <summary>
    /// Gets a value indicating whether the open library's next automatic backup is due, though it may still wait: for the
    /// minutes after opening, for other work, or after a failure.
    /// </summary>
    public bool IsOverdue => session.Current?.Library.Id is { } id
        && BackupSchedule.IsOverdue(settings.Automatic(id).Interval, settings.LastBackupAt(id), clock.GetUtcNow());

    /// <summary>
    /// Gets a value indicating whether the schedule is waiting a day after a failed or cancelled try, or hours after a
    /// backup it made, so nothing starts soon even if one is due.
    /// </summary>
    public bool IsPutOff => timing.IsResting;

    /// <summary>
    /// Starts following the open library, once; later calls do nothing.
    /// </summary>
    public void Start()
    {
        if (started || disposed)
        {
            return;
        }

        started = true;
        timer.Tick += (_, _) => Check();
        runner.AutomaticEnded += OnAutomaticEnded;
        session.CurrentChanged += OnCurrentChanged;
        Follow();
    }

    /// <summary>
    /// Shortens the wait after opening and the time between two looks, for a check in the real app.
    /// </summary>
    /// <param name="delay">Both times.</param>
    public void Hurry(TimeSpan delay)
    {
        timing.StartDelay = delay;
        timer.Stop();
        timer.Interval = delay;
        Follow();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        disposed = true;
        session.CurrentChanged -= OnCurrentChanged;
        runner.AutomaticEnded -= OnAutomaticEnded;
        timer.Dispose();
    }

    private void OnCurrentChanged(object? sender, EventArgs e) => post(Follow);

    // Notices another library, the same one opened again (also after a restore), and changed choices.
    private void Follow()
    {
        if (disposed)
        {
            return;
        }

        var current = session.Current;
        var chosen = current is null
            ? ((AutomaticBackupOptions, string)?)null
            : (settings.Automatic(current.Library.Id), settings.Folder(current.Library.Id, current.Library.Name));
        if (!ReferenceEquals(opened, current) || choices != chosen)
        {
            opened = current;
            choices = chosen;
            timing.Restart();
        }

        if (current is null)
        {
            timer.Stop();
        }
        else
        {
            timer.Start();
        }
    }

    private void Check()
    {
        Follow();
        if (opened is not { } library || choices is not { } chosen || chosen.Options.Interval == BackupInterval.Off)
        {
            return;
        }

        if (timing.ShouldCheckDrive)
        {
            _ = CheckDriveAsync(library, chosen.Folder);
            return;
        }

        // An open backup window is left alone: the user may be about to start one.
        if (runner.State == BackupRunState.Running
            || runner.IsDialogOpen
            || runner.BlockedReason is not null
            || restores is { Finished.IsCompleted: false }
            || choice is { IsOpen: true }
            || !timing.MayStart(chosen.Options.Interval, settings.LastBackupAt(library.Library.Id)))
        {
            return;
        }

        _ = runner.StartAutomaticAsync();
    }

    private void OnAutomaticEnded(object? sender, AutomaticBackupEndedEventArgs e)
    {
        // The library may have been closed or opened again meanwhile, which starts the timing over.
        if (!ReferenceEquals(e.Library, opened))
        {
            return;
        }

        timing.Ended(e.Outcome);
        if (e.Failure == BackUpLibraryFailure.FolderNotFound)
        {
            _ = CheckDriveAsync(e.Library, e.Folder);
        }
    }

    // A drive that isn't there can take long to answer, so only one check runs at a time.
    private async Task CheckDriveAsync(IOpenLibrary library, string folder)
    {
        if (checkingDrive)
        {
            return;
        }

        checkingDrive = true;
        try
        {
            var connected = await sender.Send(new IsBackupDriveConnectedQuery(folder));
            if (ReferenceEquals(library, opened) && choices?.Folder == folder)
            {
                timing.DriveChecked(connected);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogDriveCheckFailed(log, exception);
        }
        finally
        {
            checkingDrive = false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't look for the backup folder's drive")]
    private static partial void LogDriveCheckFailed(ILogger logger, Exception exception);
}
