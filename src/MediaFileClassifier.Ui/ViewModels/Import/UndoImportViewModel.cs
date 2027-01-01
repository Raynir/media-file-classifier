using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.LibraryPackages.ImportChanges;
using MediaFileClassifier.UseCases.LibraryPackages.UndoImport;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>
/// What the Undo dialog shows.
/// </summary>
public enum UndoDialogState
{
    /// <summary>Reading what would be lost.</summary>
    Loading,

    /// <summary>Asking before the undo.</summary>
    Confirm,

    /// <summary>The library is closed and being restored.</summary>
    Restoring,

    /// <summary>It can't be undone, or wasn't.</summary>
    Failed,
}

/// <summary>
/// The dialog that undoes the last metadata import (E07-S09 section 8).
/// </summary>
public sealed partial class UndoImportViewModel : ViewModelBase
{
    private readonly ILibrarySession session;
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly IFolderLauncher? folders;
    private readonly INotificationService? notifications;
    private readonly TimeProvider clock;
    private readonly ILogger log;
    private Guid importId;
    private string backupsDirectory = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="UndoImportViewModel"/> class.</summary>
    /// <param name="session">The open library.</param>
    /// <param name="sender">Sends the use cases.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="folders">Opens the backups folder.</param>
    /// <param name="notifications">Says that the import was undone.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="clock">Times the work, or <see langword="null"/> for the system clock.</param>
    public UndoImportViewModel(
        ILibrarySession session,
        ISender sender,
        Localizer localizer,
        IFolderLauncher? folders = null,
        INotificationService? notifications = null,
        ILogger<UndoImportViewModel>? logger = null,
        TimeProvider? clock = null)
    {
        this.session = session;
        this.sender = sender;
        this.localizer = localizer;
        this.folders = folders;
        this.notifications = notifications;
        this.clock = clock ?? TimeProvider.System;
        log = logger ?? NullLogger<UndoImportViewModel>.Instance;
    }

    /// <summary>Raised when the dialog should close.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Gets what the dialog shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirming), nameof(IsRestoring), nameof(IsFailed), nameof(IsClean), nameof(IsLossy), nameof(CanCancel))]
    public partial UndoDialogState State { get; private set; }

    /// <summary>Gets "This puts your library back as it was before the import on …".</summary>
    [ObservableProperty]
    public partial string Body { get; private set; } = string.Empty;

    /// <summary>Gets the changes made since the import in one line, or empty.</summary>
    [ObservableProperty]
    public partial string Changes { get; private set; } = string.Empty;

    /// <summary>Gets "Undo and lose 162 changes".</summary>
    [ObservableProperty]
    public partial string LoseText { get; private set; } = string.Empty;

    /// <summary>Gets why the import wasn't undone.</summary>
    [ObservableProperty]
    public partial string Failure { get; private set; } = string.Empty;

    /// <summary>Gets whether the previous database can be found in the backups folder by hand.</summary>
    [ObservableProperty]
    public partial bool ShowsOpenBackups { get; private set; }

    /// <summary>Gets whether the question shows.</summary>
    public bool IsConfirming => State == UndoDialogState.Confirm;

    /// <summary>Gets whether the library is being restored; the dialog can't close then.</summary>
    public bool IsRestoring => State == UndoDialogState.Restoring;

    /// <summary>Gets whether it ended without an undo.</summary>
    public bool IsFailed => State == UndoDialogState.Failed;

    /// <summary>Gets whether nothing has changed since the import.</summary>
    public bool IsClean => IsConfirming && Changes.Length == 0;

    /// <summary>Gets whether changes made since the import would be lost.</summary>
    public bool IsLossy => IsConfirming && Changes.Length > 0;

    /// <summary>Gets whether Cancel shows.</summary>
    public bool CanCancel => State is UndoDialogState.Loading or UndoDialogState.Confirm;

    /// <summary>
    /// Reads the import to undo and what has changed since.
    /// </summary>
    /// <returns>A task that completes when the dialog is ready.</returns>
    public async Task InitializeAsync()
    {
        try
        {
            if (session.Current is not { } library)
            {
                Fail("Resolve_Unavailable");
                return;
            }

            var import = (await library.ImportReport.GetAsync().ConfigureAwait(true))?.Import;
            if (import is null || await sender.Send(new GetImportChangesQuery(import.Id)).ConfigureAwait(true) is not { } changes)
            {
                Fail("Resolve_NoReport");
                return;
            }

            importId = import.Id;
            backupsDirectory = library.Layout.BackupsDirectory;
            Body = localizer.Format("Undo_Body", Format.DateTime(import.FinishedAt));
            Changes = Describe(changes);
            LoseText = localizer.Counted("Undo_Confirm_Lose", changes.Total);
            State = UndoDialogState.Confirm;
        }
#pragma warning disable CA1031 // Shown in the dialog.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            LogReadFailed(log, exception);
            Fail("Resolve_Unavailable");
        }
    }

    private string Describe(ImportChangeCounts changes)
    {
        (int Count, string Key)[] counts =
        [
            (changes.EditedItems, "Undo_Edited"),
            (changes.AnalysisResults, "Undo_Analysed"),
            (changes.ItemsAdded, "Undo_Added"),
            (changes.ItemsRemoved, "Undo_Removed"),
            (changes.CollectionsChanged, "Undo_Collections"),
            (changes.CustomFieldsChanged, "Undo_CustomFields"),
        ];
        return string.Join(" · ", counts.Where(part => part.Count > 0).Select(part => localizer.Counted(part.Key, part.Count)));
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (State != UndoDialogState.Confirm)
        {
            return;
        }

        var startedAt = clock.GetTimestamp();
        State = UndoDialogState.Restoring;
        UndoPackageImportResult result;
        try
        {
            // Away from the UI thread, so the bar keeps moving while the database is checked and copied.
            var id = importId;
            result = await Task.Run(() => sender.Send(new UndoPackageImportCommand(id))).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Shown in the dialog.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            LogUndoFailed(log, exception);
            Fail("Resolve_Unavailable");
            return;
        }

        switch (result.Outcome)
        {
            case UndoImportOutcome.Done:
                notifications?.Notify(new Notification(localizer["Undo_Done"], NotificationSeverity.Success) { Kept = true, Duration = clock.GetElapsedTime(startedAt) });
                State = UndoDialogState.Loading;
                CloseRequested?.Invoke(this, EventArgs.Empty);
                break;
            case UndoImportOutcome.NotPutBack:
                ShowsOpenBackups = folders is not null;
                Failure = localizer.Format("Undo_Failed_NotPutBack", result.DatabasePath ?? backupsDirectory);
                State = UndoDialogState.Failed;
                break;
            default:
                Fail(result.Outcome switch
                {
                    UndoImportOutcome.ImportRunning => "Resolve_ImportRunning",
                    UndoImportOutcome.NoReport => "Resolve_NoReport",
                    UndoImportOutcome.Busy => "Undo_Busy",
                    UndoImportOutcome.Expired => "Undo_Expired",
                    UndoImportOutcome.BackupDamaged => "Undo_Failed_Damaged",
                    UndoImportOutcome.NotReplaced => "Undo_Failed_NotReplaced",
                    UndoImportOutcome.OpenFailed => "Undo_Failed_OpenFailed",
                    _ => "Resolve_Unavailable",
                });
                break;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!IsRestoring)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private async Task OpenBackupsAsync()
    {
        if (folders is not null)
        {
            await folders.OpenFolderAsync(backupsDirectory).ConfigureAwait(true);
        }
    }

    private void Fail(string key)
    {
        Failure = localizer[key];
        State = UndoDialogState.Failed;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read what undoing the import would lose")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Undoing the import failed")]
    private static partial void LogUndoFailed(ILogger logger, Exception exception);
}
