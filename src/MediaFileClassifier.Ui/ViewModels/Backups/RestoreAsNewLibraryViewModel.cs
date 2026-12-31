using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Setup;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Backups;

/// <summary>
/// What the Restore as a new library window shows.
/// </summary>
public enum RestoreAsNewState
{
    /// <summary>The backup file is read.</summary>
    Checking,

    /// <summary>The file can't be restored.</summary>
    Problem,

    /// <summary>The library is on this computer already.</summary>
    AlreadyHere,

    /// <summary>The name and location of the new library.</summary>
    Form,

    /// <summary>The backup is being unpacked and opened.</summary>
    Running,

    /// <summary>The restore failed.</summary>
    Failed,
}

/// <summary>
/// The Restore as a new library window (E02-S09, design section 5). A backup of a library that is on this computer
/// offers to open it; only when that fails is a second copy offered (D1131).
/// </summary>
/// <param name="sender">Sends the queries and the command.</param>
/// <param name="session">The open library.</param>
/// <param name="locations">Gives the default location.</param>
/// <param name="opener">Opens the library that is here already.</param>
/// <param name="leave">Asks before the open library is left.</param>
/// <param name="activity">Holds the quit while the restore runs (D1135).</param>
/// <param name="notifications">Says that it's done.</param>
/// <param name="files">Picks a backup file.</param>
/// <param name="platform">Shows a folder.</param>
/// <param name="clipboard">Copies the failure.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="notices">The toasts of a switch.</param>
/// <param name="post">Runs progress on the UI thread.</param>
/// <param name="logger">The log.</param>
/// <param name="setup">The setup wizard, which a restored library ends.</param>
/// <param name="clock">Times the work, or <see langword="null"/> for the system clock.</param>
public sealed partial class RestoreAsNewLibraryViewModel(
    ISender sender,
    ILibrarySession session,
    ILibraryLocations locations,
    LibraryOpener opener,
    LeaveLibraryGuard leave,
    RestoreActivity activity,
    INotificationService notifications,
    IFileDialogs files,
    IPlatformServices platform,
    ITextClipboard clipboard,
    Localizer localizer,
    LibrarySwitchNotices? notices = null,
    Action<Action>? post = null,
    ILogger<RestoreAsNewLibraryViewModel>? logger = null,
    SetupWizardHost? setup = null,
    TimeProvider? clock = null) : ViewModelBase
{
    private const string ToastKey = "restore";

    private readonly LibraryLocationFieldsViewModel fields = new(sender, platform, locations, localizer);
    private readonly Action<Action> post = post ?? (action => UiDispatch.Post(action));
    private readonly ILogger log = logger ?? NullLogger<RestoreAsNewLibraryViewModel>.Instance;
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private CancellationTokenSource? cancellation;
    private string backupPath = string.Empty;
    private string libraryName = string.Empty;
    private string? existing;
    private string? leftOver;
    private bool secondCopy;
    private bool followingFields;
    private bool windowClosed;
    private RestoreLibraryStage stage;
    private double? fraction;

    /// <summary>
    /// Raised when the window should close.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Gets the new library's name and location.
    /// </summary>
    public LibraryLocationFieldsViewModel Fields => fields;

    /// <summary>
    /// Gets what the window shows.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChecking), nameof(IsProblem), nameof(IsAlreadyHere), nameof(IsForm), nameof(IsRunning), nameof(IsFailed), nameof(Announcement))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial RestoreAsNewState State { get; private set; }

    /// <summary>
    /// Gets what the backup is, above the fields.
    /// </summary>
    [ObservableProperty]
    public partial string Heading { get; private set; } = string.Empty;

    /// <summary>
    /// Gets what the current state says: the problem, where the library is, or why the restore failed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Announcement))]
    public partial string Message { get; private set; } = string.Empty;

    /// <summary>
    /// Gets why a second copy is offered, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSecondCopyMessage), nameof(Announcement))]
    public partial string? SecondCopyMessage { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the library that is here can be opened: not when it's the open one.
    /// </summary>
    [ObservableProperty]
    public partial bool CanOpenExisting { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a folder of a failed restore is left to show.
    /// </summary>
    [ObservableProperty]
    public partial bool HasLeftOver { get; private set; }

    /// <summary>Gets a value indicating whether the file is being read.</summary>
    public bool IsChecking => State == RestoreAsNewState.Checking;

    /// <summary>Gets a value indicating whether the file can't be restored.</summary>
    public bool IsProblem => State == RestoreAsNewState.Problem;

    /// <summary>Gets a value indicating whether the library is here already.</summary>
    public bool IsAlreadyHere => State == RestoreAsNewState.AlreadyHere;

    /// <summary>Gets a value indicating whether the fields show.</summary>
    public bool IsForm => State == RestoreAsNewState.Form;

    /// <summary>Gets a value indicating whether the restore runs.</summary>
    public bool IsRunning => State == RestoreAsNewState.Running;

    /// <summary>Gets a value indicating whether the restore failed.</summary>
    public bool IsFailed => State == RestoreAsNewState.Failed;

    /// <summary>Gets a value indicating whether a second copy is offered.</summary>
    public bool HasSecondCopyMessage => SecondCopyMessage is not null;

    /// <summary>Gets the title while the restore runs.</summary>
    public string RunningTitle => localizer.Format("Restore_Running_Title", fields.Name);

    /// <summary>Gets the two steps of the restore.</summary>
    public IReadOnlyList<BackupStep> Steps =>
    [
        Step("Restore_Step_Unpack", RestoreLibraryStage.Unpacking),
        Step("Restore_Step_Open", RestoreLibraryStage.Opening),
    ];

    /// <summary>Gets a value indicating whether the restore can still be cancelled.</summary>
    public bool CanCancelRestore => stage == RestoreLibraryStage.Unpacking;

    /// <summary>Gets a value indicating whether the progress is unknown.</summary>
    public bool IsIndeterminate => fraction is null;

    /// <summary>Gets the progress in percent.</summary>
    public double Percent => (fraction ?? 0) * 100;

    /// <summary>Gets what a screen reader is told.</summary>
    public string Announcement => State switch
    {
        RestoreAsNewState.Running => localizer.Format("Restore_Announce_Started", fields.Name),
        RestoreAsNewState.Problem or RestoreAsNewState.AlreadyHere or RestoreAsNewState.Failed => Message,
        RestoreAsNewState.Form => fields.Error ?? SecondCopyMessage ?? string.Empty,
        _ => string.Empty,
    };

    /// <summary>
    /// Asks for a backup file.
    /// </summary>
    /// <returns>The file, or <see langword="null"/> when none was chosen.</returns>
    public Task<string?> PickBackupAsync() => files.PickOpenFileAsync(new OpenFileRequest(
        localizer["Restore_PickFile"],
        [new FileTypeFilter(localizer["Restore_FileType"], ["*.mfcbackup", "*.db"])]));

    /// <summary>
    /// Reads the backup and shows what can be done with it.
    /// </summary>
    /// <param name="path">The backup file.</param>
    /// <returns>A task that completes when the file is read.</returns>
    public async Task InitializeAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!followingFields)
        {
            followingFields = true;
            fields.ValidityChanged += (_, _) => RestoreCommand.NotifyCanExecuteChanged();
            fields.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(LibraryLocationFieldsViewModel.Error))
                {
                    OnPropertyChanged(nameof(Announcement));
                }
            };
        }

        backupPath = path;
        secondCopy = false;
        SecondCopyMessage = null;
        State = RestoreAsNewState.Checking;
        using var source = new CancellationTokenSource();
        cancellation = source;
        try
        {
            var check = await Task.Run(() => sender.Send(new CheckLibraryBackupQuery(path), source.Token), source.Token);
            source.Token.ThrowIfCancellationRequested();
            Show(check);
        }
        catch (OperationCanceledException)
        {
            Close();
        }
        catch (Exception ex)
        {
            LogCheckFailed(log, ex);
            ShowProblem(localizer["Restore_NotReadable"]);
        }
        finally
        {
            cancellation = null;
        }
    }

    /// <summary>
    /// Stops what the window was doing when it closed.
    /// </summary>
    public void WindowClosed()
    {
        windowClosed = true;
        if (State == RestoreAsNewState.Checking)
        {
            cancellation?.Cancel();
        }
    }

    private void Show(LibraryBackupCheck check)
    {
        var problem = check.State switch
        {
            RestoreSourceState.NotABackup => localizer["Restore_NotABackup"],
            RestoreSourceState.MetadataPackage => localizer["Restore_MetadataPackage"],
            RestoreSourceState.Damaged => localizer["Restore_Damaged"],
            RestoreSourceState.NewerVersion => localizer["Restore_Newer"],
            RestoreSourceState.NotReadable => localizer["Restore_NotReadable"],
            _ => null,
        };
        if (problem is not null)
        {
            ShowProblem(problem);
            return;
        }

        libraryName = check.LibraryName ?? Path.GetFileNameWithoutExtension(backupPath);
        List<string> parts = [localizer.Format("RestoreNew_Heading", libraryName)];
        if (check.CreatedAt is { } created)
        {
            parts.Add(Format.DateTime(created));
        }

        if (check.ItemCount is { } count)
        {
            parts.Add(localizer.Format(count == 1 ? "Export_Items_One" : "Export_Items_Other", Format.Number((long)count)));
        }

        Heading = string.Join(" · ", parts);
        fields.RequiredBytes = check.RequiredBytes;
        fields.Name = libraryName;
        if (check.IsOpenLibrary && session.Current is { } open)
        {
            ShowExisting(open.Layout.RootDirectory);
        }
        else if (check.ExistingLibraryDirectory is { } directory)
        {
            ShowExisting(directory);
        }
        else
        {
            State = RestoreAsNewState.Form;
        }
    }

    private void ShowProblem(string message)
    {
        Message = message;
        State = RestoreAsNewState.Problem;
    }

    private void ShowExisting(string directory)
    {
        existing = directory;
        CanOpenExisting = session.Current is not { } open || !SameFolder(open.Layout.RootDirectory, directory);
        Message = localizer.Format("RestoreNew_Already", libraryName, ParentOf(directory));
        State = RestoreAsNewState.AlreadyHere;
    }

    private static bool SameFolder(string first, string second) => string.Equals(
        Path.TrimEndingDirectorySeparator(first), Path.TrimEndingDirectorySeparator(second), StringComparison.OrdinalIgnoreCase);

    private static string? ParentOf(string directory) => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory));

    [RelayCommand]
    private async Task ChooseAnotherAsync()
    {
        if (await PickBackupAsync() is { } path && !windowClosed)
        {
            await InitializeAsync(path);
        }
    }

    [RelayCommand]
    private async Task OpenExistingAsync()
    {
        if (State != RestoreAsNewState.AlreadyHere || existing is not { } directory)
        {
            return;
        }

        // The opener asks about the open library and says why a library doesn't open.
        var result = await opener.OpenAsync(directory);
        if (result is { Succeeded: true })
        {
            EndSetupWizard();
        }

        if (result is null || windowClosed)
        {
            return;
        }

        if (result.Succeeded)
        {
            Close();
            return;
        }

        secondCopy = true;
        SecondCopyMessage = localizer.Format("RestoreNew_CouldNotOpen", libraryName, ParentOf(directory))
            + (result.Error is { } error ? " " + localizer.Get("LibraryOpenError_" + error) : string.Empty);
        fields.Name = localizer.Format("RestoreNew_SecondName", libraryName);
        State = RestoreAsNewState.Form;
    }

    // A restored library needs no setup: the wizard ends as "Skip setup" ends it (DNEW-264).
    private void EndSetupWizard() => setup?.Current?.SkipSetupCommand.Execute(null);

    private bool CanRestore() => State == RestoreAsNewState.Form && fields.IsValid;

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreAsync()
    {
        // The window stays usable while the question about the open library is up.
        var name = fields.Name;
        var location = fields.Location;
        if (!await leave.ConfirmLeaveAsync() || windowClosed || State != RestoreAsNewState.Form)
        {
            return;
        }

        stage = RestoreLibraryStage.Unpacking;
        fraction = null;
        var startedAt = this.clock.GetTimestamp();
        State = RestoreAsNewState.Running;
        RaiseProgress();
        using var source = new CancellationTokenSource();
        cancellation = source;
        using var running = activity.Begin();
        try
        {
            var command = new RestoreLibraryAsNewCommand(backupPath, location, name, new ProgressPosts(this)) { AllowSecondCopy = secondCopy };
            var result = await Task.Run(() => sender.Send(command, source.Token));
            if (result.Succeeded)
            {
                EndSetupWizard();
                notices?.Opened(result.Left, null);
                notifications.Notify(new Notification(localizer.Format("RestoreNew_Done_Toast", name), NotificationSeverity.Success, Key: ToastKey, AlwaysShow: true) { Kept = true, Duration = this.clock.GetElapsedTime(startedAt) });
                State = RestoreAsNewState.Form;
                Close();
            }
            else
            {
                Fail(result);
            }
        }
        catch (OperationCanceledException)
        {
            State = RestoreAsNewState.Form;
        }
        catch (Exception ex)
        {
            LogRestoreFailed(log, ex);
            Fail(new RestoreLibraryAsNewResult(RestoreLibraryAsNewFailure.Other));
        }
        finally
        {
            cancellation = null;
        }
    }

    private void Fail(RestoreLibraryAsNewResult result)
    {
        if (result is { Failure: RestoreLibraryAsNewFailure.AlreadyOnThisComputer, LibraryDirectory: { } directory })
        {
            ShowExisting(directory);
            return;
        }

        if (result is { Failure: RestoreLibraryAsNewFailure.Location, LocationError: { } error })
        {
            State = RestoreAsNewState.Form;
            fields.Error = fields.Message(error);
            return;
        }

        var drive = BackupTexts.Drive(fields.Location);
        var message = result.Failure switch
        {
            RestoreLibraryAsNewFailure.BackupMissing => localizer["Restore_Missing"],
            RestoreLibraryAsNewFailure.BackupNotReadable => localizer["Restore_NotReadable"],
            RestoreLibraryAsNewFailure.BackupDamaged => localizer["Restore_Damaged"],
            RestoreLibraryAsNewFailure.NotABackup => localizer["Restore_NotABackup"],
            RestoreLibraryAsNewFailure.MetadataPackage => localizer["Restore_MetadataPackage"],
            RestoreLibraryAsNewFailure.NewerVersion => localizer["Restore_Newer"],
            RestoreLibraryAsNewFailure.NoSpace when result.MissingBytes is { } missing => localizer.Format("Backup_Failed_NoSpace", drive, Format.FileSize(missing)),
            RestoreLibraryAsNewFailure.NoSpace => localizer.Format("Backup_Failed_Full", drive),
            RestoreLibraryAsNewFailure.FileTooLarge => localizer["RestoreNew_FileTooLarge"],
            RestoreLibraryAsNewFailure.NotWritable => localizer["Restore_NotWritable"],
            RestoreLibraryAsNewFailure.OpenFailed => result.OpenError is { } openError
                ? localizer["Restore_OpenFailed"] + " " + localizer.Get("LibraryOpenError_" + openError)
                : localizer["Restore_OpenFailed"],
            _ => localizer["Backup_Failed_Other"],
        };

        // Another folder solves these, so the form comes back to choose one.
        if (result is { LibraryDirectory: null, Failure: RestoreLibraryAsNewFailure.NoSpace or RestoreLibraryAsNewFailure.FileTooLarge or RestoreLibraryAsNewFailure.NotWritable })
        {
            State = RestoreAsNewState.Form;
            fields.Error = message;
            return;
        }

        Message = message;
        leftOver = result.LibraryDirectory;
        HasLeftOver = leftOver is not null;
        State = RestoreAsNewState.Failed;
    }

    [RelayCommand]
    private void Close()
    {
        if (State != RestoreAsNewState.Running)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private void CancelCheck() => cancellation?.Cancel();

    [RelayCommand]
    private void CancelRestore()
    {
        if (CanCancelRestore)
        {
            cancellation?.Cancel();
        }
    }

    [RelayCommand]
    private Task CopyDetailsAsync() => clipboard.SetTextAsync(Message);

    [RelayCommand]
    private async Task ShowLeftOverAsync()
    {
        if (leftOver is null || !platform.CanRevealInFileExplorer)
        {
            return;
        }

        var parent = Path.GetDirectoryName(leftOver)!;
        try
        {
            await platform.RevealInFileExplorerAsync(new FileLocation(new FolderHandle(parent, Path.GetFileName(parent)), Path.GetFileName(leftOver)));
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
        if (State != RestoreAsNewState.Running)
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

    [LoggerMessage(Level = LogLevel.Error, Message = "The restore as a new library failed")]
    private static partial void LogRestoreFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't show the folder of the failed restore")]
    private static partial void LogRevealFailed(ILogger logger, Exception exception);

    // Reports come on a background thread.
    private sealed class ProgressPosts(RestoreAsNewLibraryViewModel owner) : IProgress<RestoreLibraryProgress>
    {
        public void Report(RestoreLibraryProgress value) => owner.post(() => owner.Report(value));
    }
}
