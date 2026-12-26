using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Export;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Libraries.DeleteLibrary;
using MediaFileClassifier.UseCases.Libraries.GetLibraryBackupEstimate;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Backups;

/// <summary>
/// The Back up window (E02-S09, design section 3): the choices, then the running, done and failed states in place. The
/// backup itself is in <see cref="LibraryBackupRunner"/>, so closing the window doesn't stop it.
/// </summary>
/// <param name="sender">Sends the queries.</param>
/// <param name="session">Holds the open library.</param>
/// <param name="runner">Runs the backup.</param>
/// <param name="settings">The library's backup choices.</param>
/// <param name="platform">Picks folders.</param>
/// <param name="drives">Tells the free space.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="logger">Logger.</param>
public sealed partial class BackUpLibraryViewModel(
    ISender sender,
    ILibrarySession session,
    LibraryBackupRunner runner,
    LibraryBackupSettings settings,
    IPlatformServices platform,
    IDriveSpace drives,
    Localizer localizer,
    ILogger<BackUpLibraryViewModel>? logger = null) : ViewModelBase
{
    private readonly ILogger log = logger ?? NullLogger<BackUpLibraryViewModel>.Instance;
    private Id<Library> libraryId;
    private string libraryDirectory = string.Empty;
    private string libraryName = string.Empty;
    private LibraryBackupEstimate? estimate;
    private bool attached;

    /// <summary>
    /// Raised when the window should close.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>Gets the window's first line: the library and its size.</summary>
    [ObservableProperty]
    public partial string Heading { get; private set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the thumbnails go in.</summary>
    [ObservableProperty]
    public partial bool IncludeThumbnails { get; set; }

    /// <summary>Gets what the thumbnails add, such as <c>+ 960 MB</c>.</summary>
    [ObservableProperty]
    public partial string ThumbnailsExtra { get; private set; } = string.Empty;

    /// <summary>Gets the checkbox's accessible name.</summary>
    [ObservableProperty]
    public partial string ThumbnailsAccessibleName { get; private set; } = string.Empty;

    /// <summary>Gets the backup folder.</summary>
    [ObservableProperty]
    public partial string Folder { get; private set; } = string.Empty;

    /// <summary>Gets whether the folder is on the library's drive.</summary>
    [ObservableProperty]
    public partial bool IsSameDrive { get; private set; }

    /// <summary>Gets the size line.</summary>
    [ObservableProperty]
    public partial string SizeText { get; private set; } = string.Empty;

    /// <summary>Gets the warning that replaces the size line when there's too little space.</summary>
    [ObservableProperty]
    public partial string NoSpaceText { get; private set; } = string.Empty;

    /// <summary>Gets whether there's too little space.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BackUpCommand))]
    public partial bool IsSpaceShort { get; private set; }

    /// <summary>Gets why no backup can start now, empty when one can.</summary>
    public string BlockedText => runner.BlockedReason ?? string.Empty;

    /// <summary>Gets whether a backup has to wait.</summary>
    public bool IsBlocked => runner.BlockedReason is not null;

    /// <summary>Gets whether the choices show.</summary>
    public bool IsOptions => runner.State == BackupRunState.Idle;

    /// <summary>Gets whether the backup runs.</summary>
    public bool IsRunning => runner.State == BackupRunState.Running;

    /// <summary>Gets whether the backup was made.</summary>
    public bool IsDone => runner.State == BackupRunState.Done;

    /// <summary>Gets whether the backup failed.</summary>
    public bool IsFailed => runner.State == BackupRunState.Failed;

    /// <summary>Gets the running window's title.</summary>
    public string RunningTitle => localizer.Format("Backup_Running_Title", runner.LibraryName);

    /// <summary>Gets the steps.</summary>
    public IReadOnlyList<BackupStep> Steps =>
    [
        Step("Backup_Step_Copy", LibraryBackupStage.CopyingDatabase),
        Step("Backup_Step_Pack", LibraryBackupStage.Packing),
        Step("Backup_Step_Check", LibraryBackupStage.Checking),
    ];

    /// <summary>Gets whether the bar can't tell how far the step is.</summary>
    public bool IsIndeterminate => runner.Stage == LibraryBackupStage.Checking || runner.Fraction is null;

    /// <summary>Gets how far the step is, from 0 to 100.</summary>
    public double Percent => (runner.Fraction ?? 0) * 100;

    /// <summary>Gets the percent as text, empty when unknown.</summary>
    public string PercentText => IsIndeterminate ? string.Empty : localizer.Format("Backup_Percent", (int)Percent);

    /// <summary>Gets the done window's title.</summary>
    public string DoneTitle => runner.Backup is { } backup
        ? localizer.Format("Backup_Done_Title", Format.FileSize(backup.SizeBytes))
        : string.Empty;

    /// <summary>Gets whether the done state offers to turn on weekly backups.</summary>
    [ObservableProperty]
    public partial bool IsWeeklyOffered { get; private set; }

    /// <summary>Gets whether weekly backups were turned on from the offer.</summary>
    [ObservableProperty]
    public partial bool IsWeeklyOn { get; private set; }

    /// <summary>Gets the name of the backup file.</summary>
    public string FileName => runner.Backup is { } backup ? Path.GetFileName(backup.Path) : string.Empty;

    /// <summary>Gets why the backup failed.</summary>
    public string FailureText => IsFailed
        ? BackupTexts.Failure(localizer, runner.Failure, runner.Folder, runner.MissingBytes)
        : string.Empty;

    /// <summary>Gets what a screen reader is told when the state changes.</summary>
    public string Announcement => runner.State switch
    {
        BackupRunState.Running => localizer.Get("Backup_Announce_Started"),
        BackupRunState.Done => localizer.Get("Backup_Announce_Done"),
        BackupRunState.Failed => localizer.Format("Backup_Announce_Failed", FailureText),
        _ => string.Empty,
    };

    /// <summary>
    /// Loads the choices and follows a running backup.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the window can show.</returns>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        // A backup that ended while the window was closed was said by a toast.
        runner.Acknowledge();
        runner.IsDialogOpen = true;
        runner.Watch();
        if (!attached)
        {
            attached = true;
            runner.Changed += OnRunnerChanged;
        }

        if (session.Current is not { } library)
        {
            return;
        }

        libraryId = library.Library.Id;
        libraryName = library.Library.Name;
        libraryDirectory = library.Layout.RootDirectory;
        Folder = settings.Folder(libraryId, libraryName);
        IncludeThumbnails = settings.IncludeThumbnails(libraryId);
        Heading = libraryName;
        UpdateSize();

        try
        {
            var info = await sender.Send(new GetLibraryDeletionInfoQuery(libraryDirectory), cancellationToken);
            Heading = localizer.Format("Backup_Heading", libraryName, Items(info.ItemCount));
            estimate = await sender.Send(new GetLibraryBackupEstimateQuery(), cancellationToken);
            UpdateSize();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Without the sizes the backup can still be made: it checks the space itself.
            LogLoadFailed(log, ex);
        }
    }

    /// <summary>
    /// Stops following the backup; it goes on.
    /// </summary>
    public void WindowClosed()
    {
        if (attached)
        {
            attached = false;
            runner.Changed -= OnRunnerChanged;
        }

        runner.IsDialogOpen = false;
        runner.Acknowledge();
    }

    partial void OnIncludeThumbnailsChanged(bool value) => UpdateSize();

    private string Items(int count) =>
        localizer.Format(count == 1 ? "Export_Items_One" : "Export_Items_Other", Format.Number((long)count));

    private bool CanBackUp() => !IsSpaceShort && !IsBlocked;

    private bool CanTryAgain() => !IsBlocked;

    [RelayCommand(CanExecute = nameof(CanBackUp))]
    private void BackUp()
    {
        if (session.Current?.Library.Id != libraryId)
        {
            Close();
            return;
        }

        settings.Save(libraryId, Folder, IncludeThumbnails);
        _ = runner.StartAsync(libraryName, Folder, IncludeThumbnails);
    }

    [RelayCommand]
    private async Task ChangeFolderAsync()
    {
        if (await platform.PickFolderAsync(localizer.Get("Backup_PickFolder")) is not { } picked)
        {
            return;
        }

        Folder = picked.Id;
        settings.Save(libraryId, Folder, IncludeThumbnails);
        runner.Acknowledge();
        UpdateSize();
    }

    // Once per library, after a backup made by hand (E02-S09). It is used up once it has been on screen.
    private void UpdateWeeklyOffer()
    {
        if (!IsDone)
        {
            IsWeeklyOffered = false;
            IsWeeklyOn = false;
        }
        else if (!runner.IsAutomatic
            && !IsWeeklyOffered
            && !IsWeeklyOn
            && !settings.WeeklyOffered(libraryId)
            && settings.Automatic(libraryId).Interval == BackupInterval.Off)
        {
            settings.RecordWeeklyOffer(libraryId);
            IsWeeklyOffered = true;
        }
    }

    [RelayCommand]
    private void TurnOnWeekly()
    {
        settings.SaveAutomatic(libraryId, settings.Automatic(libraryId) with { Interval = BackupInterval.Weekly });
        IsWeeklyOn = true;
        IsWeeklyOffered = false;
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void CancelBackup() => runner.Cancel();

    [RelayCommand]
    private Task ShowInFolderAsync() => runner.RevealAsync();

    [RelayCommand(CanExecute = nameof(CanTryAgain))]
    private void TryAgain() => _ = runner.RetryAsync();

    private void UpdateSize()
    {
        IsSameDrive = SameDrive(Folder, libraryDirectory);
        if (estimate is null)
        {
            ThumbnailsExtra = string.Empty;
            ThumbnailsAccessibleName = localizer.Get("Backup_Thumbnails");
            SizeText = string.Empty;
            IsSpaceShort = false;
            return;
        }

        var thumbnails = Format.FileSize(estimate.ThumbnailBytes);
        ThumbnailsExtra = localizer.Format("Backup_Thumbnails_Extra", thumbnails);
        ThumbnailsAccessibleName = localizer.Format("Backup_Thumbnails_Name", thumbnails);
        var required = estimate.RequiredBytes(IncludeThumbnails);
        var drive = drives.Get(Folder);
        var name = drive?.Drive ?? BackupTexts.Drive(Folder);
        IsSpaceShort = drive is { } space && space.FreeBytes < required;
        SizeText = localizer.Format("Backup_Size", Format.FileSize(estimate.SizeBytes(IncludeThumbnails)), Format.FileSize(required), name);
        NoSpaceText = IsSpaceShort
            ? localizer.Format("Backup_Size_Short", Format.FileSize(required), name, Format.FileSize(drive!.Value.FreeBytes))
            : string.Empty;
    }

    private static bool SameDrive(string folder, string library) =>
        Path.GetPathRoot(folder) is { Length: > 0 } root && string.Equals(root, Path.GetPathRoot(library), StringComparison.OrdinalIgnoreCase);

    private BackupStep Step(string labelKey, LibraryBackupStage stage)
    {
        var state = IsDone || runner.Stage > stage
            ? BackupStepState.Done
            : runner.Stage == stage ? BackupStepState.Current : BackupStepState.Pending;
        var label = localizer.Get(labelKey);
        var name = state switch
        {
            BackupStepState.Done => localizer.Format("Backup_Step_Done", label),
            BackupStepState.Pending => localizer.Format("Backup_Step_Pending", label),
            _ => IsIndeterminate ? label : localizer.Format("Backup_Step_Current", label, (int)Percent),
        };
        return new BackupStep(label, state, name);
    }

    private void OnRunnerChanged(object? sender, EventArgs e)
    {
        foreach (var property in (string[])[nameof(IsOptions), nameof(IsRunning), nameof(IsDone), nameof(IsFailed), nameof(RunningTitle), nameof(Steps), nameof(IsIndeterminate), nameof(Percent), nameof(PercentText), nameof(DoneTitle), nameof(FileName), nameof(FailureText), nameof(Announcement), nameof(BlockedText), nameof(IsBlocked)])
        {
            OnPropertyChanged(property);
        }

        if (IsOptions)
        {
            UpdateSize();
        }

        UpdateWeeklyOffer();

        BackUpCommand.NotifyCanExecuteChanged();
        TryAgainCommand.NotifyCanExecuteChanged();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read the library's size for the backup window")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);
}
