using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.UseCases.Libraries.GetLibraryBackupFiles;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// Settings › Library › Backups (E02-S09): the last backup, backing up and restoring, the automatic backups, the folder,
/// and undoing the last restore.
/// </summary>
public sealed partial class LibraryBackupsSectionViewModel : LibrarySectionViewModel
{
    private readonly ILibrarySession session;
    private readonly ISender sender;
    private readonly LibraryBackupSettings settings;
    private readonly IBackupDialogs dialogs;
    private readonly IPlatformServices platform;
    private readonly IFolderLauncher folders;
    private readonly Localizer localizer;
    private readonly LibraryBackupRunner runner;
    private readonly LibraryBackupScheduler scheduler;
    private string? restoreId;
    private Id<Library>? shownId;
    private BackupRunState lastState;
    private bool showing;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryBackupsSectionViewModel"/> class.
    /// </summary>
    /// <param name="session">Holds the open library.</param>
    /// <param name="commands">The Library menu's backup commands.</param>
    /// <param name="runner">The backup, after which the last one changes.</param>
    /// <param name="scheduler">Says whether an automatic backup is due.</param>
    /// <param name="sender">Sends the queries.</param>
    /// <param name="settings">The library's backup folder.</param>
    /// <param name="dialogs">Asks to undo a restore.</param>
    /// <param name="platform">Picks folders.</param>
    /// <param name="folders">Opens the backup folder.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="post">Posts to the UI thread; tests replace it.</param>
    public LibraryBackupsSectionViewModel(
        ILibrarySession session,
        CommandRegistry commands,
        LibraryBackupRunner runner,
        LibraryBackupScheduler scheduler,
        ISender sender,
        LibraryBackupSettings settings,
        IBackupDialogs dialogs,
        IPlatformServices platform,
        IFolderLauncher folders,
        Localizer localizer,
        Action<Action>? post = null)
        : base(session, post)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(runner);

        this.session = session;
        this.sender = sender;
        this.settings = settings;
        this.dialogs = dialogs;
        this.platform = platform;
        this.folders = folders;
        this.localizer = localizer;
        this.runner = runner;
        this.scheduler = scheduler;
        IntervalOptions =
        [
            .. Enum.GetValues<BackupInterval>().Select(interval => new ChoiceOptionViewModel(interval, $"Backups_Interval_{interval}", localizer)),
        ];
        SelectedInterval = IntervalOptions[0];
        lastState = runner.State;
        localizer.Changed += (_, _) => OnLanguageChanged();
        BackUp = commands[BackupCommands.BackUp];
        Restore = commands[BackupCommands.Restore];
        runner.Changed += (_, _) => OnRunnerChanged();
    }

    /// <summary>Gets how often an automatic backup can be made.</summary>
    public IReadOnlyList<ChoiceOptionViewModel> IntervalOptions { get; }

    /// <summary>Gets Back up library….</summary>
    public AppCommand BackUp { get; }

    /// <summary>Gets Restore library….</summary>
    public AppCommand Restore { get; }

    /// <summary>Gets the last backup in the folder, or that there is none.</summary>
    [ObservableProperty]
    public partial string LastBackupText { get; private set; } = string.Empty;

    /// <summary>Gets or sets how often an automatic backup is made.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutomatic))]
    public partial ChoiceOptionViewModel SelectedInterval { get; set; }

    /// <summary>Gets or sets how many automatic backups are kept; <see langword="null"/> while the box is empty.</summary>
    [ObservableProperty]
    public partial decimal? KeepLast { get; set; }

    /// <summary>Gets or sets whether automatic backups hold the thumbnails.</summary>
    [ObservableProperty]
    public partial bool IncludeThumbnails { get; set; }

    /// <summary>Gets whether automatic backups are on.</summary>
    public bool IsAutomatic => SelectedInterval.Value is not BackupInterval.Off;

    /// <summary>Gets the fewest automatic backups that can be kept.</summary>
    public decimal MinKeepLast { get; } = AutomaticBackupOptions.MinKeepLast;

    /// <summary>Gets the most automatic backups that can be kept.</summary>
    public decimal MaxKeepLast { get; } = AutomaticBackupOptions.MaxKeepLast;

    /// <summary>Gets whether an automatic backup is due and starts soon.</summary>
    [ObservableProperty]
    public partial bool IsDue { get; private set; }

    /// <summary>Gets why the last automatic backup failed, or nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailed))]
    public partial string FailedText { get; private set; } = string.Empty;

    /// <summary>Gets whether the failed line shows.</summary>
    public bool HasFailed => FailedText.Length > 0;

    /// <summary>Gets why no backup can be made now, when the failed line shows.</summary>
    public string BlockedText => HasFailed ? runner.BlockedReason ?? string.Empty : string.Empty;

    /// <summary>Gets whether <see cref="BlockedText"/> shows.</summary>
    public bool IsBlocked => BlockedText.Length > 0;

    /// <summary>Gets the backup folder.</summary>
    [ObservableProperty]
    public partial string Folder { get; private set; } = string.Empty;

    /// <summary>Gets whether the folder exists, so it can be shown.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowFolderCommand))]
    public partial bool FolderExists { get; private set; }

    /// <summary>Gets what the last restore brought back.</summary>
    [ObservableProperty]
    public partial string RestoredText { get; private set; } = string.Empty;

    /// <summary>Gets whether the last restore can still be undone.</summary>
    [ObservableProperty]
    public partial bool CanUndo { get; private set; }

    /// <summary>Gets whether the folder was changed here, which leaves earlier backups behind.</summary>
    [ObservableProperty]
    public partial bool FolderChanged { get; private set; }

    /// <summary>Puts the saved number back into a box left empty.</summary>
    public void RestoreKeepLast()
    {
        if (KeepLast is null && shownId is { } id)
        {
            KeepLast = settings.Automatic(id).KeepLast;
        }
    }

    /// <inheritdoc />
    protected override async Task LoadAsync()
    {
        if (session.Current is not { } library)
        {
            return;
        }

        // The settings need no disk, so they show at once, whatever the folder's drive takes to answer.
        ShowAutomatic();
        var id = library.Library.Id;
        var folder = settings.Folder(id, library.Library.Name);
        var list = await sender.Send(new GetLibraryBackupFilesQuery(folder, id));
        var restore = await sender.Send(new GetLibraryRestoreQuery());
        if (session.Current?.Library.Id != id)
        {
            return;
        }

        Folder = folder;
        FolderExists = list.FolderFound;
        LastBackupText = list.Backups.Count > 0
            ? localizer.Format("Backups_Last", Format.DateTime(list.Backups[0].Info.CreatedAt), Format.FileSize(list.Backups[0].SizeBytes))
            : localizer.Get("Backups_None");
        restoreId = restore?.Id;
        CanUndo = restore is not null;
        RestoredText = restore is null ? string.Empty : localizer.Format("Backups_Restored", Format.DateTime(restore.BackupCreatedAt));
    }

    /// <inheritdoc />
    protected override void OnShown() => runner.Watch();

    /// <inheritdoc />
    protected override void OnLibraryChanged()
    {
        FolderChanged = false;
        CanUndo = false;
        restoreId = null;
        shownId = null;
        IsDue = false;
        FailedText = string.Empty;
    }

    partial void OnSelectedIntervalChanged(ChoiceOptionViewModel value) => SaveAutomatic();

    partial void OnKeepLastChanged(decimal? value) => SaveAutomatic();

    partial void OnIncludeThumbnailsChanged(bool value) => SaveAutomatic();

    private void SaveAutomatic()
    {
        // An emptied box keeps the number saved before. A null selection is the list being rebuilt.
        if (showing || shownId is not { } id || SelectedInterval?.Value is not BackupInterval interval)
        {
            return;
        }

        var keepLast = KeepLast is { } number ? (int)number : settings.Automatic(id).KeepLast;
        settings.SaveAutomatic(id, new AutomaticBackupOptions(interval, keepLast, IncludeThumbnails));
        ShowStatus(id);
    }

    private void ShowAutomatic()
    {
        if (session.Current?.Library.Id is not { } id)
        {
            return;
        }

        var options = settings.Automatic(id);
        showing = true;
        try
        {
            SelectedInterval = IntervalOptions.First(option => (BackupInterval)option.Value == options.Interval);
            KeepLast = options.KeepLast;
            IncludeThumbnails = options.IncludeThumbnails;
        }
        finally
        {
            showing = false;
        }

        shownId = id;
        ShowStatus(id);
    }

    // The lines under the last backup: a failure, or that a backup is due. Neither while the schedule is off.
    private void ShowStatus(Id<Library> id)
    {
        var failed = IsAutomatic && settings.LastAutomatic(id) is { Failure: { } } last ? last : null;
        FailedText = failed is { Failure: { } failure }
            ? localizer.Format("Backups_Failed", Format.DateTime(failed.At), BackupTexts.Failure(localizer, failure, failed.Folder, failed.MissingBytes))
            : string.Empty;
        IsDue = IsAutomatic && failed is null && runner.State != BackupRunState.Running && !scheduler.IsPutOff && scheduler.IsOverdue;
        OnPropertyChanged(nameof(BlockedText));
        OnPropertyChanged(nameof(IsBlocked));
        TryAgainCommand.NotifyCanExecuteChanged();
    }

    private void OnRunnerChanged()
    {
        var state = runner.State;
        var changed = state != lastState;
        lastState = state;

        // Also back to idle: the backup window closed, where weekly backups may have been turned on.
        if (changed)
        {
            ShowAutomatic();
            if (state is BackupRunState.Done or BackupRunState.Failed)
            {
                _ = RefreshAsync();
            }
        }
        else if (state != BackupRunState.Running && shownId is { } id)
        {
            ShowStatus(id);
        }
    }

    private void OnLanguageChanged()
    {
        foreach (var option in IntervalOptions)
        {
            option.RefreshTexts();
        }

        if (shownId is { } id)
        {
            ShowStatus(id);
        }
    }

    private bool CanTryAgain() => HasFailed && runner.State != BackupRunState.Running && runner.BlockedReason is null;

    [RelayCommand(CanExecute = nameof(CanTryAgain))]
    private void TryAgain() => _ = runner.StartAutomaticAsync();

    [RelayCommand]
    private async Task ChangeFolderAsync()
    {
        if (session.Current is not { } library || await platform.PickFolderAsync(localizer.Get("Backup_PickFolder")) is not { } picked)
        {
            return;
        }

        var id = library.Library.Id;
        settings.Save(id, picked.Id, settings.IncludeThumbnails(id));
        FolderChanged = true;
        await LoadAsync();
    }

    [RelayCommand(CanExecute = nameof(FolderExists))]
    private Task ShowFolderAsync() => folders.OpenFolderAsync(Folder);

    [RelayCommand]
    private async Task UndoRestoreAsync()
    {
        if (restoreId is { } id)
        {
            await dialogs.ShowUndoRestoreAsync(id);
            await RefreshAsync();
        }
    }
}
