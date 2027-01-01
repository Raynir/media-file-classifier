using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Backups;

/// <summary>
/// What the Restore window shows.
/// </summary>
public enum RestoreDialogState
{
    /// <summary>The backups to choose from.</summary>
    List,

    /// <summary>The chosen backup is checked.</summary>
    Checking,

    /// <summary>The question before a restore.</summary>
    Confirm,

    /// <summary>The question before a restore is undone.</summary>
    ConfirmUndo,

    /// <summary>The library's data is replaced.</summary>
    Running,

    /// <summary>The restore failed.</summary>
    Failed,
}

/// <summary>
/// The Restore window (E02-S09, design section 4): the list, the check, the question, the progress and the failure, and
/// undoing the last restore. It restores the open library.
/// </summary>
/// <param name="sender">Sends the queries and commands.</param>
/// <param name="session">Holds the open library.</param>
/// <param name="settings">The library's backup folder.</param>
/// <param name="unsaved">Asks about staged changes.</param>
/// <param name="activity">Tells the quit guard about the restore.</param>
/// <param name="notifications">Says that the library was restored.</param>
/// <param name="files">Picks a backup file.</param>
/// <param name="platform">Shows the kept data in its folder.</param>
/// <param name="clipboard">Copies the details of a failure.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="post">Posts to the UI thread; tests replace it.</param>
/// <param name="logger">Logger.</param>
/// <param name="clock">Times the work, or <see langword="null"/> for the system clock.</param>
public sealed partial class RestoreLibraryViewModel(
    ISender sender,
    ILibrarySession session,
    LibraryBackupSettings settings,
    UnsavedChangesGuard unsaved,
    RestoreActivity activity,
    INotificationService notifications,
    IFileDialogs files,
    IPlatformServices platform,
    ITextClipboard clipboard,
    Localizer localizer,
    Action<Action>? post = null,
    ILogger<RestoreLibraryViewModel>? logger = null,
    TimeProvider? clock = null) : ViewModelBase
{
    private const string ToastKey = "restore";

    private readonly Action<Action> post = post ?? (action => UiDispatch.Post(action));
    private readonly ILogger log = logger ?? NullLogger<RestoreLibraryViewModel>.Instance;
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private long startedAt;
    private CancellationTokenSource? cancellation;
    private IOpenLibrary? library;
    private RestoreBackupRow? target;
    private string? undoId;
    private RestoreLibraryStage stage;
    private double? fraction;
    private bool windowClosed;

    /// <summary>
    /// Raised when the window should close.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Gets or sets what opens the Back up window from the empty list.
    /// </summary>
    public Func<Task>? BackUp { get; set; }

    /// <summary>
    /// Gets or sets what runs after the toast's Undo restore.
    /// </summary>
    public Func<string, Task>? Undo { get; set; }

    /// <summary>
    /// Gets or sets how a backup of another library is restored as a new one.
    /// </summary>
    public Func<string, Task>? RestoreAsNew { get; set; }

    /// <summary>
    /// Gets the checked backup of another library, which can become a new library, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOtherLibraryBackup))]
    public partial string? OtherLibraryBackup { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the list message offers a new library.
    /// </summary>
    public bool HasOtherLibraryBackup => OtherLibraryBackup is not null;

    /// <summary>Gets what the window shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsList), nameof(IsChecking), nameof(IsConfirm), nameof(IsConfirmUndo), nameof(IsRunning), nameof(IsFailed), nameof(IsEmpty), nameof(HasBackups), nameof(Announcement))]
    public partial RestoreDialogState State { get; private set; }

    /// <summary>Gets the list's first line.</summary>
    [ObservableProperty]
    public partial string ListHeading { get; private set; } = string.Empty;

    /// <summary>Gets or sets the chosen backup.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial RestoreBackupRow? Selected { get; set; }

    /// <summary>Gets why the chosen file can't be restored, empty when nothing was tried.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasListMessage))]
    public partial string ListMessage { get; private set; } = string.Empty;

    /// <summary>Gets whether the backup folder can't be found.</summary>
    [ObservableProperty]
    public partial bool IsFolderMissing { get; private set; }

    /// <summary>Gets whether the list has been read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(HasBackups))]
    public partial bool IsLoaded { get; private set; }

    /// <summary>Gets the question's title.</summary>
    [ObservableProperty]
    public partial string ConfirmTitle { get; private set; } = string.Empty;

    /// <summary>Gets the question's lines.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> ConfirmLines { get; private set; } = [];

    /// <summary>Gets why the restore failed.</summary>
    [ObservableProperty]
    public partial string FailureText { get; private set; } = string.Empty;

    /// <summary>Gets the folder that holds the data when it couldn't be put back, or <see langword="null"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeptData), nameof(CanChooseAnother))]
    public partial string? KeptDataPath { get; private set; }

    /// <summary>Gets the backups.</summary>
    public ObservableCollection<RestoreBackupRow> Backups { get; } = [];

    /// <summary>Gets whether the list shows.</summary>
    public bool IsList => State == RestoreDialogState.List;

    /// <summary>Gets whether a backup is checked.</summary>
    public bool IsChecking => State == RestoreDialogState.Checking;

    /// <summary>Gets whether the restore is asked about.</summary>
    public bool IsConfirm => State == RestoreDialogState.Confirm;

    /// <summary>Gets whether the undo is asked about.</summary>
    public bool IsConfirmUndo => State == RestoreDialogState.ConfirmUndo;

    /// <summary>Gets whether the data is replaced; the window can't be closed then.</summary>
    public bool IsRunning => State == RestoreDialogState.Running;

    /// <summary>Gets whether the restore failed.</summary>
    public bool IsFailed => State == RestoreDialogState.Failed;

    /// <summary>Gets whether there is no backup to choose.</summary>
    public bool IsEmpty => IsList && IsLoaded && Backups.Count == 0;

    /// <summary>Gets whether there are backups to choose from.</summary>
    public bool HasBackups => Backups.Count > 0;

    /// <summary>Gets whether a message about the chosen file shows.</summary>
    public bool HasListMessage => ListMessage.Length > 0;

    /// <summary>Gets whether the data was left in a folder.</summary>
    public bool HasKeptData => KeptDataPath is not null;

    /// <summary>Gets whether another backup can be tried; not once no library is open.</summary>
    public bool CanChooseAnother => KeptDataPath is null && undoId is null;

    /// <summary>Gets the running window's title.</summary>
    public string RunningTitle => localizer.Format("Restore_Running_Title", library?.Library.Name);

    /// <summary>Gets the steps.</summary>
    public IReadOnlyList<BackupStep> Steps
    {
        get
        {
            List<BackupStep> steps =
            [
                Step("Restore_Step_Close", RestoreLibraryStage.Closing),
                Step("Restore_Step_Replace", RestoreLibraryStage.Replacing),
                Step("Restore_Step_Open", RestoreLibraryStage.Opening),
            ];
            if (undoId is null)
            {
                steps.Insert(0, Step("Restore_Step_Unpack", RestoreLibraryStage.Unpacking));
            }

            return steps;
        }
    }

    /// <summary>Gets whether the restore can still be cancelled: only before the library is closed.</summary>
    public bool CanCancelRestore => undoId is null && stage == RestoreLibraryStage.Unpacking;

    /// <summary>Gets whether the bar can't tell how far the step is.</summary>
    public bool IsIndeterminate => fraction is null;

    /// <summary>Gets how far the step is, from 0 to 100.</summary>
    public double Percent => (fraction ?? 0) * 100;

    /// <summary>Gets what a screen reader is told when the state changes.</summary>
    public string Announcement => State switch
    {
        RestoreDialogState.Running => localizer.Format("Restore_Announce_Started", library?.Library.Name),
        RestoreDialogState.Failed => FailureText,
        _ => string.Empty,
    };

    /// <summary>
    /// Shows the backups of the open library.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the list is read.</returns>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        library = session.Current;
        if (library is null)
        {
            return;
        }

        ListHeading = localizer.Format("Restore_List_Heading", library.Library.Name);
        await ReloadAsync(cancellationToken);
    }

    /// <summary>
    /// Asks whether the last restore of the open library is undone.
    /// </summary>
    /// <param name="restoreId">The restore.</param>
    public void InitializeUndo(string restoreId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(restoreId);

        library = session.Current;
        undoId = restoreId;
        ConfirmTitle = localizer["Restore_Undo_Title"];
        ConfirmLines = [localizer.Format("Restore_Undo_Question", library?.Library.Name)];
        State = RestoreDialogState.ConfirmUndo;
    }

    /// <summary>
    /// Stops what the window was doing when it closed.
    /// </summary>
    public void WindowClosed()
    {
        windowClosed = true;
        if (State == RestoreDialogState.Checking)
        {
            cancellation?.Cancel();
        }
    }

    private async Task ReloadAsync(CancellationToken cancellationToken)
    {
        if (library is not { } open)
        {
            return;
        }

        var list = await sender.Send(new GetRestorableBackupsQuery(settings.ChosenFolder(open.Library.Id) ?? settings.Folder(open.Library.Id, open.Library.Name)), cancellationToken);
        IsFolderMissing = !list.FolderFound && settings.ChosenFolder(open.Library.Id) is not null;
        Backups.Clear();
        foreach (var backup in list.Backups)
        {
            Backups.Add(Row(backup));
        }

        Selected = Backups.FirstOrDefault();
        IsLoaded = true;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasBackups));
    }

    private RestoreBackupRow Row(RestorableBackup backup)
    {
        var date = Format.DateTime(backup.CreatedAt);
        var kind = backup.Kind switch
        {
            RestorableBackupKind.Automatic => "Restore_Kind_Automatic",
            RestorableBackupKind.BeforeUpdate => "Restore_Kind_BeforeUpdate",
            RestorableBackupKind.BeforeImport => "Restore_Kind_BeforeImport",
            RestorableBackupKind.BeforeRestore => "Restore_Kind_BeforeRestore",
            _ => null,
        };
        var kindText = kind is null ? string.Empty : localizer.Get(kind);
        var items = backup.ItemCount is { } count
            ? localizer.Format(count == 1 ? "Export_Items_One" : "Export_Items_Other", Format.Number((long)count))
            : string.Empty;
        var size = Format.FileSize(backup.SizeBytes);
        var name = string.Join(", ", new[] { date, kind is null ? string.Empty : localizer.Get(kind + "_Name"), items, size }.Where(part => part.Length > 0));
        return new RestoreBackupRow(backup.Path, backup.CreatedAt, date, kindText, items, size, name);
    }

    [RelayCommand]
    private async Task TryAgainAsync() => await ReloadAsync(CancellationToken.None);

    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        var request = new OpenFileRequest(
            localizer["Restore_PickFile"],
            [new FileTypeFilter(localizer["Restore_FileType"], ["*.mfcbackup", "*.db"])]);
        if (await files.PickOpenFileAsync(request) is not { } path)
        {
            return;
        }

        var info = new FileInfo(path);
        var size = info.Exists ? Format.FileSize(info.Length) : string.Empty;
        var row = new RestoreBackupRow(path, info.Exists ? new DateTimeOffset(info.LastWriteTimeUtc) : default(DateTimeOffset), Path.GetFileName(path), string.Empty, string.Empty, size, Path.GetFileName(path));
        foreach (var existing in Backups.Where(backup => string.Equals(backup.Path, path, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            Backups.Remove(existing);
        }

        Backups.Insert(0, row);
        Selected = row;
        ListMessage = string.Empty;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasBackups));
    }

    [RelayCommand]
    private async Task BackUpLibraryAsync()
    {
        Close();
        if (BackUp is { } open)
        {
            await open();
        }
    }

    private bool CanNext() => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanNext))]
    private async Task NextAsync()
    {
        if (State != RestoreDialogState.List || Selected is not { } row)
        {
            return;
        }

        ListMessage = string.Empty;
        OtherLibraryBackup = null;
        State = RestoreDialogState.Checking;
        using var source = new CancellationTokenSource();
        cancellation = source;
        try
        {
            var check = await Task.Run(() => sender.Send(new CheckLibraryBackupQuery(row.Path), source.Token), source.Token);
            source.Token.ThrowIfCancellationRequested();
            if (Problem(check) is { } problem)
            {
                ListMessage = problem;
                OtherLibraryBackup = check is { State: RestoreSourceState.Ok, IsOpenLibrary: false } ? row.Path : null;
                State = RestoreDialogState.List;
                return;
            }

            target = row with { CreatedAt = check.CreatedAt ?? row.CreatedAt };
            await AskAsync(check);
        }
        catch (OperationCanceledException)
        {
            State = RestoreDialogState.List;
        }
        catch (Exception ex)
        {
            LogCheckFailed(log, ex);
            ListMessage = localizer["Restore_NotReadable"];
            State = RestoreDialogState.List;
        }
        finally
        {
            cancellation = null;
        }
    }

    private string? Problem(LibraryBackupCheck check) => check.State switch
    {
        RestoreSourceState.NotABackup => localizer["Restore_NotABackup"],
        RestoreSourceState.MetadataPackage => localizer["Restore_MetadataPackage"],
        RestoreSourceState.Damaged => localizer["Restore_Damaged"],
        RestoreSourceState.NewerVersion => localizer["Restore_Newer"],
        RestoreSourceState.NotReadable => localizer["Restore_NotReadable"],
        _ when !check.IsOpenLibrary => localizer.Format("Restore_OtherLibrary", check.LibraryName, library?.Library.Name),
        _ when check.MissingBytes is { } => localizer.Format("Restore_NoSpace", Format.FileSize(check.RequiredBytes), Drive()),
        _ => null,
    };

    private string Drive() => library is null ? string.Empty : BackupTexts.Drive(library.Layout.RootDirectory);

    private async Task AskAsync(LibraryBackupCheck check)
    {
        var date = Format.DateTime(target!.CreatedAt);
        ConfirmTitle = localizer.Format("Restore_Confirm_Title", library?.Library.Name, date);
        List<string> lines =
        [
            localizer["Restore_Confirm_Lost"],
            localizer["Restore_Confirm_Media"],
            localizer["Restore_Confirm_Kept"],
        ];
        if (check.NeedsUpdate)
        {
            lines.Add(localizer["Restore_Confirm_Older"]);
        }

        if (await sender.Send(new GetLeaveLibraryStatusQuery()) is { } status)
        {
            if (status.ContinuingItems > 0)
            {
                lines.Add(localizer["Restore_Confirm_Processing"]);
            }

            lines.AddRange(status.LostWork.Distinct().Order().Select(kind => localizer.Get("SwitchLibrary_" + kind)));
        }

        ConfirmLines = lines;
        State = RestoreDialogState.Confirm;
    }

    // The message and its offer belong to the backup that was checked.
    partial void OnSelectedChanged(RestoreBackupRow? value)
    {
        if (OtherLibraryBackup is { } checkedPath && !string.Equals(checkedPath, value?.Path, StringComparison.OrdinalIgnoreCase))
        {
            OtherLibraryBackup = null;
            ListMessage = string.Empty;
        }
    }

    [RelayCommand]
    private async Task RestoreAsNewLibraryAsync()
    {
        if (State != RestoreDialogState.List || OtherLibraryBackup is not { } path || RestoreAsNew is not { } restoreAsNew)
        {
            return;
        }

        Close();
        await restoreAsNew(path);
    }

    [RelayCommand]
    private void CancelCheck() => cancellation?.Cancel();

    [RelayCommand]
    private void Back() => State = RestoreDialogState.List;

    [RelayCommand]
    private void Close()
    {
        if (State != RestoreDialogState.Running)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private void CancelRestore()
    {
        if (CanCancelRestore)
        {
            cancellation?.Cancel();
        }
    }

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (State is not (RestoreDialogState.Confirm or RestoreDialogState.ConfirmUndo) || library is null)
        {
            return;
        }

        // The window stays usable while the question about staged changes is up: a Back or a close takes the restore back.
        var (asked, chosen) = (State, target);
        if (!await unsaved.ConfirmLeaveAsync() || windowClosed || State != asked || !ReferenceEquals(target, chosen))
        {
            return;
        }

        // Another library may have been opened while the question was up.
        if (session.Current?.Library.Id != library.Library.Id)
        {
            Close();
            return;
        }

        stage = undoId is null ? RestoreLibraryStage.Unpacking : RestoreLibraryStage.Closing;
        fraction = null;
        startedAt = this.clock.GetTimestamp();
        State = RestoreDialogState.Running;
        RaiseProgress();
        using var source = new CancellationTokenSource();
        cancellation = source;
        using var running = activity.Begin();
        try
        {
            var progress = new ProgressPosts(this);
            var id = undoId;
            var path = target?.Path;
            var result = await Task.Run(() => id is null
                ? sender.Send(new RestoreLibraryFromBackupCommand(path!, progress), source.Token)
                : sender.Send(new UndoLibraryRestoreCommand(id, progress), source.Token));
            if (result.Succeeded)
            {
                Succeeded(result);
            }
            else
            {
                Fail(result);
            }
        }
        catch (OperationCanceledException)
        {
            // Only unpacking can be cancelled: the library was never closed.
            State = undoId is null ? RestoreDialogState.List : RestoreDialogState.ConfirmUndo;
        }
        catch (Exception ex)
        {
            LogRestoreFailed(log, ex);
            Fail(new RestoreFromBackupResult(RestoreFromBackupFailure.Other));
        }
        finally
        {
            cancellation = null;
        }
    }

    private void Succeeded(RestoreFromBackupResult result)
    {
        var name = library!.Library.Name;
        var message = undoId is null
            ? localizer.Format("Restore_Done_Toast", name, Format.DateTime(target!.CreatedAt))
            : localizer.Format("Restore_Undone_Toast", name);
        var id = library.Library.Id;

        // The toast stays; with another library open by then, its button does nothing.
        var action = undoId is null && !result.OtherIsOpen && result.Kept is { } kept && Undo is { } undo
            ? new NotificationAction(localizer["Restore_Undo"], () => session.Current?.Library.Id == id ? undo(kept.Id) : Task.CompletedTask)
            : null;
        notifications.Notify(new Notification(message, NotificationSeverity.Success, action, ToastKey, AlwaysShow: true, Sticky: true)
        {
            Kept = true,
            Library = NotificationLibrary.From(library),
            Duration = this.clock.GetElapsedTime(startedAt),
        });
        State = RestoreDialogState.List;
        Close();
    }

    private void Fail(RestoreFromBackupResult result)
    {
        var failure = result.Failure ?? RestoreFromBackupFailure.Other;
        KeptDataPath = failure == RestoreFromBackupFailure.NotPutBack ? result.DataPath : null;
        var reason = failure switch
        {
            RestoreFromBackupFailure.Busy => localizer["Backup_Disabled_Task"],
            RestoreFromBackupFailure.ImportRunning => localizer["Backup_Disabled_Import"],
            RestoreFromBackupFailure.BackupMissing => localizer["Restore_Missing"],
            RestoreFromBackupFailure.BackupNotReadable => localizer["Restore_NotReadable"],
            RestoreFromBackupFailure.BackupDamaged => localizer["Restore_Damaged"],
            RestoreFromBackupFailure.NotABackup => localizer["Restore_NotABackup"],
            RestoreFromBackupFailure.MetadataPackage => localizer["Restore_MetadataPackage"],
            RestoreFromBackupFailure.NewerVersion => localizer["Restore_Newer"],
            RestoreFromBackupFailure.OtherLibrary => localizer.Format("Restore_OtherLibrary", result.OtherLibraryName, library?.Library.Name),
            RestoreFromBackupFailure.NoSpace when result.MissingBytes is { } missing => localizer.Format("Backup_Failed_NoSpace", Drive(), Format.FileSize(missing)),
            RestoreFromBackupFailure.NoSpace => localizer.Format("Backup_Failed_Full", Drive()),
            RestoreFromBackupFailure.FileTooLarge => localizer["Restore_FileTooLarge"],
            RestoreFromBackupFailure.NotWritable => localizer["Restore_NotWritable"],
            RestoreFromBackupFailure.UndoExpired => localizer["Restore_UndoExpired"],
            RestoreFromBackupFailure.NotReplaced => localizer["Restore_NotReplaced"],
            RestoreFromBackupFailure.OpenFailed => localizer["Restore_OpenFailed"],
            RestoreFromBackupFailure.NotPutBack => localizer.Format("Restore_NotPutBack", result.DataPath),
            _ => localizer["Backup_Failed_Other"],
        };
        FailureText = KeptDataPath is null ? reason + Environment.NewLine + localizer["Backup_Failed_Unchanged"] : reason;
        State = RestoreDialogState.Failed;
    }

    [RelayCommand]
    private Task CopyDetailsAsync() => clipboard.SetTextAsync(FailureText);

    [RelayCommand]
    private async Task ChooseAnotherAsync()
    {
        // The failed restore may have reopened the library.
        library = session.Current;
        State = RestoreDialogState.List;
        await ReloadAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task ShowKeptDataAsync()
    {
        if (KeptDataPath is not { } path || !platform.CanRevealInFileExplorer)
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

    private BackupStep Step(string labelKey, RestoreLibraryStage step)
    {
        var state = stage > step ? BackupStepState.Done : stage == step ? BackupStepState.Current : BackupStepState.Pending;
        var label = localizer.Get(labelKey);
        var name = state switch
        {
            BackupStepState.Done => localizer.Format("Backup_Step_Done", label),
            BackupStepState.Pending => localizer.Format("Backup_Step_Pending", label),
            _ => fraction is null ? label : localizer.Format("Backup_Step_Current", label, (int)Percent),
        };
        return new BackupStep(label, state, name);
    }

    private void Report(RestoreLibraryProgress value)
    {
        if (State != RestoreDialogState.Running)
        {
            return;
        }

        stage = value.Stage;
        fraction = value.Fraction;
        RaiseProgress();
    }

    private void RaiseProgress()
    {
        foreach (var property in (string[])[nameof(RunningTitle), nameof(Steps), nameof(CanCancelRestore), nameof(IsIndeterminate), nameof(Percent)])
        {
            OnPropertyChanged(property);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't check the backup")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The restore failed")]
    private static partial void LogRestoreFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't show the kept data in its folder")]
    private static partial void LogRevealFailed(ILogger logger, Exception exception);

    // Reports come on a background thread.
    private sealed class ProgressPosts(RestoreLibraryViewModel owner) : IProgress<RestoreLibraryProgress>
    {
        public void Report(RestoreLibraryProgress value) => owner.post(() => owner.Report(value));
    }
}
