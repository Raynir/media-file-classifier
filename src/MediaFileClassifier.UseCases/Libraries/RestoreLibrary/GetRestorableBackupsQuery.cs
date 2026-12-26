using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

/// <summary>
/// Lists what the open library can be restored from (MFC-365), newest first: its <c>.mfcbackup</c> files in a folder, the
/// app's own copies, and the data that earlier restores replaced. Damaged databases that the app kept aren't listed
/// (D449). The content isn't checked: <see cref="CheckLibraryBackupQuery"/> does that for the one the user picks.
/// </summary>
/// <param name="BackupFolder">The library's backup folder, or <c>null</c> when it has none yet.</param>
public sealed record GetRestorableBackupsQuery(string? BackupFolder) : IRequest<RestorableBackupList>;

/// <summary>
/// What the open library can be restored from.
/// </summary>
/// <param name="FolderFound">
/// <c>false</c> when the backup folder can't be read, e.g. because its drive isn't connected. The app's own copies are
/// listed all the same.
/// </param>
/// <param name="Backups">The backups, newest first. Empty when no library is open.</param>
public sealed record RestorableBackupList(bool FolderFound, IReadOnlyList<RestorableBackup> Backups);

/// <summary>
/// Something the open library can be restored from.
/// </summary>
/// <param name="Path">What <see cref="CheckLibraryBackupQuery"/> and <see cref="RestoreLibraryFromBackupCommand"/> take.</param>
/// <param name="Kind">Who made it, and why.</param>
/// <param name="CreatedAt">The time of the data in it.</param>
/// <param name="SizeBytes">Its size on disk.</param>
public sealed record RestorableBackup(string Path, RestorableBackupKind Kind, DateTimeOffset CreatedAt, long SizeBytes)
{
    /// <summary>
    /// Gets the items in it, or <c>null</c> for the app's own copies.
    /// </summary>
    public int? ItemCount { get; init; }

    /// <summary>
    /// Gets a value indicating whether a newer version of the app made it, so this one can't restore it.
    /// </summary>
    public bool IsNewerVersion { get; init; }
}

/// <summary>
/// Who made a backup, and why.
/// </summary>
public enum RestorableBackupKind
{
    /// <summary>
    /// The user made it.
    /// </summary>
    Manual,

    /// <summary>
    /// The schedule made it (D1019).
    /// </summary>
    Automatic,

    /// <summary>
    /// The app's copy from before it updated the library.
    /// </summary>
    BeforeUpdate,

    /// <summary>
    /// The app's copy from before a metadata import.
    /// </summary>
    BeforeImport,

    /// <summary>
    /// The data that a restore, or the undo of one, replaced.
    /// </summary>
    BeforeRestore,
}

/// <summary>
/// Handles <see cref="GetRestorableBackupsQuery"/>.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="backups">Lists the backup files.</param>
/// <param name="store">Lists the app's own copies.</param>
/// <param name="files">Lists what restores replaced.</param>
/// <param name="logger">Logger.</param>
public sealed class GetRestorableBackupsQueryHandler(
    ILibrarySession session,
    ILibraryBackupFiles backups,
    ILibraryStore store,
    ILibraryRestoreFiles files,
    ILogger<GetRestorableBackupsQueryHandler> logger) : IRequestHandler<GetRestorableBackupsQuery, RestorableBackupList>
{
    /// <inheritdoc />
    public async Task<RestorableBackupList> Handle(GetRestorableBackupsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library)
        {
            return new RestorableBackupList(FolderFound: true, []);
        }

        IReadOnlyList<LibraryBackupFile>? inFolder = [];
        if (!string.IsNullOrWhiteSpace(request.BackupFolder))
        {
            inFolder = await backups.ListAsync(request.BackupFolder, library.Library.Id, cancellationToken).ConfigureAwait(false);
        }

        var importCopy = await FindImportCopyAsync(library, cancellationToken).ConfigureAwait(false);
        var own = await Task.Run(() => ListOwn(library.Layout, importCopy), cancellationToken).ConfigureAwait(false);
        return new RestorableBackupList(
            inFolder is not null,
            [.. (inFolder ?? []).Select(ToBackup).Concat(own).OrderByDescending(backup => backup.CreatedAt)]);
    }

    private static RestorableBackup ToBackup(LibraryBackupFile file) =>
        new(file.Path, file.Info.IsAutomatic ? RestorableBackupKind.Automatic : RestorableBackupKind.Manual, file.Info.CreatedAt, file.SizeBytes)
        {
            ItemCount = file.Info.ItemCount,
            IsNewerVersion = file.Info.FormatVersion > LibraryBackupFormat.Version || file.Info.SchemaVersion > Library.CurrentSchemaVersion,
        };

    private List<RestorableBackup> ListOwn(LibraryLayout layout, string? importCopy)
    {
        var own = new List<RestorableBackup>();
        try
        {
            own.AddRange(files.GetKept(layout).Select(kept => new RestorableBackup(kept.DatabasePath, RestorableBackupKind.BeforeRestore, kept.KeptAt, kept.SizeBytes)));

            // The app copies an older library before it updates it, so a copy with the current schema was made for an import.
            var pending = new PendingImportBackups(layout, logger);
            foreach (var copy in store.GetBackups(layout.RootDirectory))
            {
                var file = new FileInfo(copy.Path);
                if (!file.Exists)
                {
                    continue;
                }

                var isBeforeImport = copy.SchemaVersion == Library.CurrentSchemaVersion
                    || file.Name.Equals(importCopy, StringComparison.OrdinalIgnoreCase)
                    || pending.Contains(copy.Path);
                own.Add(new RestorableBackup(copy.Path, isBeforeImport ? RestorableBackupKind.BeforeImport : RestorableBackupKind.BeforeUpdate, copy.CreatedAt, file.Length)
                {
                    IsNewerVersion = copy.SchemaVersion > Library.CurrentSchemaVersion,
                });
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Couldn't list the app's own copies of {Library}", layout.RootDirectory);
        }

        return own;
    }

    private async Task<string?> FindImportCopyAsync(IOpenLibrary library, CancellationToken cancellationToken)
    {
        try
        {
            return (await library.ImportReport.GetAsync(cancellationToken).ConfigureAwait(false))?.Import.BackupFileName;
        }
#pragma warning disable CA1031 // Only the label of a copy depends on it, and a damaged library is what a restore is for.
        catch (Exception exception) when (exception is not OutOfMemoryException && !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "Couldn't read which copy the last metadata import of {Library} made", library.Layout.RootDirectory);
            return null;
        }
    }
}
