using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Maintenance;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// Where the backup is.
/// </summary>
public enum BackupRunState
{
    /// <summary>No backup, or the user has dealt with the last one.</summary>
    Idle,

    /// <summary>A backup is being made.</summary>
    Running,

    /// <summary>The backup was made.</summary>
    Done,

    /// <summary>The backup failed.</summary>
    Failed,
}

/// <summary>
/// Runs the library backups, one at a time: the manual one for the window and the status bar, which goes on when the
/// window is closed (E02-S09), and the automatic one, which only the status bar shows (MFC-368). A backup isn't a job. Use
/// it on the UI thread.
/// </summary>
/// <param name="sender">Sends the backup command.</param>
/// <param name="notifications">Says how it ended when the window is closed.</param>
/// <param name="platform">Shows the backup in its folder.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="post">Posts to the UI thread; tests replace it.</param>
/// <param name="logger">Logger.</param>
/// <param name="imports">The metadata import, which a backup waits for.</param>
/// <param name="maintenance">The other library tasks, which a backup waits for.</param>
/// <param name="session">Tells whether the library of a failed backup is still the open one.</param>
/// <param name="toasts">Takes back the toast about an earlier backup.</param>
/// <param name="settings">The choices for automatic backups, and where the last backup is remembered.</param>
/// <param name="clock">Clock.</param>
public sealed partial class LibraryBackupRunner(
    ISender sender,
    INotificationService notifications,
    IPlatformServices platform,
    Localizer localizer,
    Action<Action>? post = null,
    ILogger<LibraryBackupRunner>? logger = null,
    ILibrarySession? session = null,
    NotificationService? toasts = null,
    MetadataImportRunner? imports = null,
    MaintenanceRunner? maintenance = null,
    LibraryBackupSettings? settings = null,
    TimeProvider? clock = null) : IDisposable
{
    private const string ToastKey = "backup";

    private readonly Action<Action> post = post ?? (action => UiDispatch.Post(action));
    private readonly ILogger log = logger ?? NullLogger<LibraryBackupRunner>.Instance;
    private CancellationTokenSource? cancellation;
    private Task running = Task.CompletedTask;
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private long startedAt;

    // The failures of automatic backups already told in this app session; a success of the library takes them out.
    private readonly HashSet<(Id<Library> Library, BackUpLibraryFailure Failure)> told = [];
    private IOpenLibrary? library;
    private int keepLast;
    private bool stopped;
    private bool watching;

    /// <summary>
    /// Raised on the UI thread when anything below changes.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Raised on the UI thread when an automatic backup ended, before <see cref="Changed"/>.
    /// </summary>
    public event EventHandler<AutomaticBackupEndedEventArgs>? AutomaticEnded;

    /// <summary>
    /// Gets why no backup can start now (design section 3), or <see langword="null"/>.
    /// </summary>
    public string? BlockedReason
    {
        get
        {
            if (imports?.State == ImportRunState.Running)
            {
                return localizer.Get("Backup_Disabled_Import");
            }

            return maintenance?.Current is not null ? localizer.Get("Backup_Disabled_Task") : null;
        }
    }

    /// <summary>
    /// Raises <see cref="Changed"/> when an import or a library task starts or ends too. Calling it again does nothing.
    /// </summary>
    public void Watch()
    {
        if (watching)
        {
            return;
        }

        watching = true;
        if (imports is not null)
        {
            imports.Changed += OnBlockerChanged;
        }

        if (maintenance is not null)
        {
            maintenance.Changed += OnBlockerChanged;
        }
    }

    /// <summary>Gets where the backup is.</summary>
    public BackupRunState State { get; private set; }

    /// <summary>Gets a value indicating whether the schedule made or makes the last backup.</summary>
    public bool IsAutomatic { get; private set; }

    /// <summary>Gets the name of the library backed up.</summary>
    public string LibraryName { get; private set; } = string.Empty;

    /// <summary>Gets the folder the backup goes to.</summary>
    public string Folder { get; private set; } = string.Empty;

    /// <summary>Gets whether the thumbnails go in.</summary>
    public bool IncludeThumbnails { get; private set; }

    /// <summary>Gets what the running backup is doing.</summary>
    public LibraryBackupStage Stage { get; private set; }

    /// <summary>Gets how far the stage is, from 0 to 1, or <see langword="null"/> when that can't be told.</summary>
    public double? Fraction { get; private set; }

    /// <summary>Gets the backup made.</summary>
    public LibraryBackupFile? Backup { get; private set; }

    /// <summary>Gets why it failed.</summary>
    public BackUpLibraryFailure Failure { get; private set; }

    /// <summary>Gets how much space was missing, when known.</summary>
    public long? MissingBytes { get; private set; }

    /// <summary>Gets or sets a value indicating whether the window is open, so no toast is needed.</summary>
    public bool IsDialogOpen { get; set; }

    /// <summary>
    /// Starts a backup of the open library. Does nothing while one runs.
    /// </summary>
    /// <param name="libraryName">The library's name.</param>
    /// <param name="folder">Where the backup goes.</param>
    /// <param name="includeThumbnails">Whether the thumbnails go in.</param>
    /// <returns>A task that completes when the backup has ended, however it ended.</returns>
    public Task StartAsync(string libraryName, string folder, bool includeThumbnails)
    {
        ArgumentNullException.ThrowIfNull(libraryName);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        if (State == BackupRunState.Running)
        {
            return running;
        }

        if (BlockedReason is not null)
        {
            return Task.CompletedTask;
        }

        toasts?.Dismiss(KeyFor(session?.Current));
        return Start(libraryName, folder, includeThumbnails, isAutomatic: false);
    }

    /// <summary>
    /// Starts an automatic backup of the open library with its saved choices. Does nothing while a backup runs or must
    /// wait, or once the app is quitting.
    /// </summary>
    /// <returns>A task that completes when the backup has ended, however it ended.</returns>
    public Task StartAutomaticAsync() => StartAutomaticAsync(retry: false);

    private Task StartAutomaticAsync(bool retry)
    {
        if (State == BackupRunState.Running)
        {
            return running;
        }

        if (stopped || BlockedReason is not null || settings is null || session?.Current?.Library is not { } current)
        {
            return Task.CompletedTask;
        }

        var options = settings.Automatic(current.Id);
        keepLast = options.KeepLast;
        if (retry)
        {
            // The toast is gone, so the reason is told again, also when only a later try fails for it.
            told.RemoveWhere(entry => entry.Library == current.Id);
            toasts?.Dismiss(KeyFor(session.Current));
        }

        return Start(current.Name, settings.Folder(current.Id, current.Name), options.IncludeThumbnails, isAutomatic: true);
    }

    private Task Start(string libraryName, string folder, bool includeThumbnails, bool isAutomatic)
    {
        library = session?.Current;
        IsAutomatic = isAutomatic;
        LibraryName = libraryName;
        Folder = folder;
        IncludeThumbnails = includeThumbnails;
        Stage = LibraryBackupStage.CopyingDatabase;
        Fraction = null;
        Backup = null;
        MissingBytes = null;
        startedAt = clock.GetTimestamp();
        State = BackupRunState.Running;
        cancellation = new CancellationTokenSource();
        RaiseChanged();
        return running = RunAsync(cancellation);
    }

    /// <summary>
    /// Starts the last backup again, unless another library is open by now. An automatic one uses the choices of now, such as
    /// another folder.
    /// </summary>
    /// <returns>A task that completes when it has ended.</returns>
    public Task RetryAsync() => RetryAsync(LastAttempt());

    private Task RetryAsync(Attempt attempt)
    {
        if (attempt.Folder.Length == 0 || session?.Current?.Library.Id != attempt.Library)
        {
            return Task.CompletedTask;
        }

        // Pressed on the toast while the window is closed: say why nothing starts, and offer it again.
        if (BlockedReason is { } reason && !IsDialogOpen)
        {
            NotifyFailed(reason, attempt);
            return Task.CompletedTask;
        }

        return attempt.IsAutomatic ? StartAutomaticAsync(retry: true) : StartAsync(attempt.Name, attempt.Folder, attempt.IncludeThumbnails);
    }

    /// <summary>
    /// Stops the running backup; nothing is left of it.
    /// </summary>
    public void Cancel() => cancellation?.Cancel();

    /// <summary>
    /// Stops the running backup and waits until its temporary files are gone.
    /// </summary>
    /// <returns>A task that completes when the backup has ended.</returns>
    public Task CancelAndWaitAsync()
    {
        Cancel();
        return running;
    }

    /// <summary>
    /// Stops the running backup as <see cref="CancelAndWaitAsync"/> does, and starts no automatic one any more: the app is
    /// quitting.
    /// </summary>
    /// <returns>A task that completes when the backup has ended.</returns>
    public Task StopAsync()
    {
        stopped = true;
        return CancelAndWaitAsync();
    }

    /// <inheritdoc />
    public void Dispose() => cancellation?.Dispose();

    /// <summary>
    /// Forgets how the last backup ended.
    /// </summary>
    public void Acknowledge()
    {
        if (State is BackupRunState.Done or BackupRunState.Failed)
        {
            State = BackupRunState.Idle;
            RaiseChanged();
        }
    }

    /// <summary>
    /// Shows the backup just made in its folder.
    /// </summary>
    /// <returns>A task that completes when the file manager was asked.</returns>
    public async Task RevealAsync()
    {
        if (Backup?.Path is not { } path || !platform.CanRevealInFileExplorer)
        {
            return;
        }

        var folder = Path.GetDirectoryName(path)!;
        try
        {
            await platform.RevealInFileExplorerAsync(new FileLocation(new FolderHandle(folder, Path.GetFileName(folder)), Path.GetFileName(path)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRevealFailed(log, ex);
        }
    }

    private async Task RunAsync(CancellationTokenSource source)
    {
        BackUpLibraryResult result;
        try
        {
            var command = new BackUpLibraryCommand(Folder, IncludeThumbnails, IsAutomatic, IsAutomatic ? keepLast : null, new ProgressPosts(this, source));
            result = await sender.Send(command, source.Token);
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the user, or the library closed while the database was copied.
            End(source, BackupRunState.Idle);
            return;
        }
        catch (Exception ex)
        {
            LogBackupFailed(log, ex);
            result = new BackUpLibraryResult(null, BackUpLibraryFailure.Other);
        }

        // An automatic backup whose library closed, or that found another one running, is made another time.
        if (IsAutomatic
            && !result.Succeeded
            && (result.Failure is BackUpLibraryFailure.NoLibrary or BackUpLibraryFailure.AlreadyRunning || !ReferenceEquals(session?.Current, library)))
        {
            End(source, BackupRunState.Idle);
            return;
        }

        Backup = result.Backup;
        Failure = result.Failure ?? BackUpLibraryFailure.Other;
        MissingBytes = result.MissingBytes;
        End(source, result.Succeeded ? BackupRunState.Done : BackupRunState.Failed);
    }

    private void End(CancellationTokenSource source, BackupRunState state)
    {
        cancellation = null;
        source.Dispose();
        State = state;
        Record(state);
        if (state == BackupRunState.Done && library is { } made)
        {
            told.RemoveWhere(entry => entry.Library == made.Library.Id);
        }

        var tell = !IsAutomatic || MustTell(state);
        if (IsAutomatic && library is { } backedUp)
        {
            var (outcome, failure) = state switch
            {
                BackupRunState.Done => (AutomaticBackupOutcome.Made, (BackUpLibraryFailure?)null),
                BackupRunState.Failed => (AutomaticBackupOutcome.Failed, Failure),
                _ => (AutomaticBackupOutcome.Cancelled, null),
            };
            AutomaticEnded?.Invoke(this, new AutomaticBackupEndedEventArgs(backedUp, outcome, failure, Folder));
        }

        RaiseChanged();
        // With the dialog open the result is only kept in the history (D1345).
        if (IsAutomatic && state == BackupRunState.Done)
        {
            // Silent, but an earlier "couldn't back up" isn't true any more.
            toasts?.Dismiss(KeyFor(library));
        }
        else if (!tell)
        {
            return;
        }
        else if (state == BackupRunState.Done)
        {
            notifications.Notify(new Notification(
                localizer.Format("Backup_Done_Toast", LibraryName),
                NotificationSeverity.Success,
                NotificationAction.ShowFile(localizer.Get("Backup_ShowInFolder"), Backup!.Path),
                KeyFor(library),
                AlwaysShow: true) { Kept = true, Library = NotificationLibrary.From(library), IsSeen = IsDialogOpen, Title = localizer.Get("SystemNotification_BackupDone"), Duration = clock.GetElapsedTime(startedAt) });
        }
        else if (state == BackupRunState.Failed)
        {
            NotifyFailed(BackupTexts.Failure(localizer, Failure, Folder, MissingBytes), LastAttempt());
        }
    }

    // Remembers the end for the schedule and Settings. When that can't be saved, the backup itself is still good.
    private void Record(BackupRunState state)
    {
        if (settings is null || library?.Library.Id is not { } id)
        {
            return;
        }

        try
        {
            if (state == BackupRunState.Done)
            {
                settings.RecordBackup(id, Backup!.Info.CreatedAt, Folder, IsAutomatic);
            }
            else if (state == BackupRunState.Failed && IsAutomatic)
            {
                settings.RecordAutomaticFailure(id, new AutomaticBackupResult(clock.GetUtcNow(), Folder, Failure, MissingBytes));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogRecordFailed(log, ex);
        }
    }

    // The same reason is told once in an app session, until a backup succeeds or the user pressed Try again.
    private bool MustTell(BackupRunState state) =>
        state == BackupRunState.Failed && library is not null && told.Add((library.Library.Id, Failure));

    // Each library has its own toast, so a backup of one doesn't take back what was said about another.
    private static string KeyFor(IOpenLibrary? about) => about is null ? ToastKey : $"{ToastKey}.{about.Library.Id}";

    private Attempt LastAttempt() => new(library?.Library.Id, KeyFor(library), LibraryName, Folder, IncludeThumbnails, IsAutomatic, NotificationLibrary.From(library));

    // Try again repeats the backup the toast is about, though another may have run since.
    private void NotifyFailed(string reason, Attempt attempt) => notifications.Notify(new Notification(
        attempt.IsAutomatic ? localizer.Format("Backup_AutomaticFailed_Toast", attempt.Name, reason) : localizer.Format("Backup_Failed_Toast", reason),
        NotificationSeverity.Warning,
        new NotificationAction(localizer.Get("Backup_TryAgain"), () => RetryAsync(attempt)),
        attempt.Key,
        Sticky: true) { Library = attempt.About, IsSeen = IsDialogOpen, Title = localizer.Get("SystemNotification_BackupFailed"), Details = reason });

    private void OnBlockerChanged(object? sender, EventArgs e) => post(RaiseChanged);

    private void Report(CancellationTokenSource source, LibraryBackupProgress progress)
    {
        // A report posted before the backup ended may arrive after it, or after the next one started.
        if (cancellation != source)
        {
            return;
        }

        Stage = progress.Stage;
        Fraction = progress.Fraction;
        RaiseChanged();
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    [LoggerMessage(Level = LogLevel.Error, Message = "The backup failed")]
    private static partial void LogBackupFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't remember how the backup ended")]
    private static partial void LogRecordFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't show the backup in its folder")]
    private static partial void LogRevealFailed(ILogger logger, Exception exception);

    private sealed record Attempt(
        Id<Library>? Library,
        string Key,
        string Name,
        string Folder,
        bool IncludeThumbnails,
        bool IsAutomatic,
        NotificationLibrary? About);

    // Reports come on a background thread, many per second: only a new stage or a new percent is posted on.
    private sealed class ProgressPosts(LibraryBackupRunner owner, CancellationTokenSource source) : IProgress<LibraryBackupProgress>
    {
        private (LibraryBackupStage Stage, int Percent)? last;

        public void Report(LibraryBackupProgress value)
        {
            var next = (value.Stage, value.Fraction is { } fraction ? (int)(fraction * 100) : -1);
            if (last != next)
            {
                last = next;
                owner.post(() => owner.Report(source, value));
            }
        }
    }
}
