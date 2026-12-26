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
/// Runs the manual backup for the window and the status bar (E02-S09), so it goes on when the window is closed. A backup
/// isn't a job. Use it on the UI thread.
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
    MaintenanceRunner? maintenance = null) : IDisposable
{
    private const string ToastKey = "backup";

    private readonly Action<Action> post = post ?? (action => UiDispatch.Post(action));
    private readonly ILogger log = logger ?? NullLogger<LibraryBackupRunner>.Instance;
    private CancellationTokenSource? cancellation;
    private Task running = Task.CompletedTask;
    private Id<Library>? libraryId;
    private bool watching;

    /// <summary>
    /// Raised on the UI thread when anything below changes.
    /// </summary>
    public event EventHandler? Changed;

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

        libraryId = session?.Current?.Library.Id;
        LibraryName = libraryName;
        Folder = folder;
        IncludeThumbnails = includeThumbnails;
        Stage = LibraryBackupStage.CopyingDatabase;
        Fraction = null;
        Backup = null;
        MissingBytes = null;
        State = BackupRunState.Running;
        cancellation = new CancellationTokenSource();
        toasts?.Dismiss(ToastKey);
        RaiseChanged();
        return running = RunAsync(cancellation);
    }

    /// <summary>
    /// Starts the last backup again, unless another library is open by now.
    /// </summary>
    /// <returns>A task that completes when it has ended.</returns>
    public Task RetryAsync()
    {
        if (Folder.Length == 0 || session?.Current?.Library.Id != libraryId)
        {
            return Task.CompletedTask;
        }

        // Pressed on the toast while the window is closed: say why nothing starts, and offer it again.
        if (BlockedReason is { } reason && !IsDialogOpen)
        {
            NotifyFailed(reason);
            return Task.CompletedTask;
        }

        return StartAsync(LibraryName, Folder, IncludeThumbnails);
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
            var command = new BackUpLibraryCommand(Folder, IncludeThumbnails, Progress: new ProgressPosts(this, source));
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
        RaiseChanged();
        if (IsDialogOpen)
        {
            return;
        }

        if (state == BackupRunState.Done)
        {
            notifications.Notify(new Notification(
                localizer.Format("Backup_Done_Toast", LibraryName),
                NotificationSeverity.Success,
                new NotificationAction(localizer.Get("Backup_ShowInFolder"), RevealAsync),
                ToastKey,
                AlwaysShow: true));
        }
        else if (state == BackupRunState.Failed)
        {
            NotifyFailed(BackupTexts.Failure(localizer, Failure, Folder, MissingBytes));
        }
    }

    private void NotifyFailed(string reason) => notifications.Notify(new Notification(
        localizer.Format("Backup_Failed_Toast", reason),
        NotificationSeverity.Warning,
        new NotificationAction(localizer.Get("Backup_TryAgain"), RetryAsync),
        ToastKey,
        Sticky: true));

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't show the backup in its folder")]
    private static partial void LogRevealFailed(ILogger logger, Exception exception);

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
