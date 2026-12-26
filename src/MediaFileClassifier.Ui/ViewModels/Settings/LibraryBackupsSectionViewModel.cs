using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.UseCases.Libraries.GetLibraryBackupFiles;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// Settings › Library › Backups (E02-S09): the last backup, backing up and restoring, the folder, and undoing the last
/// restore.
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
    private string? restoreId;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryBackupsSectionViewModel"/> class.
    /// </summary>
    /// <param name="session">Holds the open library.</param>
    /// <param name="commands">The Library menu's backup commands.</param>
    /// <param name="runner">The backup, after which the last one changes.</param>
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
        BackUp = commands[BackupCommands.BackUp];
        Restore = commands[BackupCommands.Restore];
        runner.Changed += (_, _) =>
        {
            if (runner.State == BackupRunState.Done)
            {
                _ = RefreshAsync();
            }
        };
    }

    /// <summary>Gets Back up library….</summary>
    public AppCommand BackUp { get; }

    /// <summary>Gets Restore library….</summary>
    public AppCommand Restore { get; }

    /// <summary>Gets the last backup in the folder, or that there is none.</summary>
    [ObservableProperty]
    public partial string LastBackupText { get; private set; } = string.Empty;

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

    /// <inheritdoc />
    protected override async Task LoadAsync()
    {
        if (session.Current is not { } library)
        {
            return;
        }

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
    protected override void OnLibraryChanged()
    {
        FolderChanged = false;
        CanUndo = false;
        restoreId = null;
    }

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
