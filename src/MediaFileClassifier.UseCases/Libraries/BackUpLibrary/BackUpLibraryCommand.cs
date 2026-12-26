using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediatR;

namespace MediaFileClassifier.UseCases.Libraries.BackUpLibrary;

/// <summary>
/// Backs up the open library to one <c>.mfcbackup</c> file (MFC-362, D1013): the database, custom covers, search pictures
/// and optional thumbnails. It runs until the backup is done, also during imports and analysis; cancelling it throws and
/// leaves nothing behind. The app's own copies before updates and imports are made by
/// <see cref="CreateLibraryBackup.CreateLibraryBackupCommand"/>.
/// </summary>
/// <param name="Folder">The folder, which is created when it's missing.</param>
/// <param name="IncludeThumbnails">Whether to include the thumbnails.</param>
/// <param name="IsAutomatic">Whether the schedule makes it; only such backups are deleted later (D1019).</param>
/// <param name="KeepLast">How many automatic backups stay once this one is made, or <c>null</c> to delete none. Only for an automatic one.</param>
/// <param name="Progress">Receives the progress on a background thread, or <c>null</c>.</param>
public sealed record BackUpLibraryCommand(
    string Folder,
    bool IncludeThumbnails = false,
    bool IsAutomatic = false,
    int? KeepLast = null,
    IProgress<LibraryBackupProgress>? Progress = null) : IRequest<BackUpLibraryResult>;

/// <summary>
/// Why a backup wasn't made. Nothing is left behind, and the library is unchanged.
/// </summary>
public enum BackUpLibraryFailure
{
    /// <summary>
    /// Another reason, which the log has.
    /// </summary>
    Other,

    /// <summary>
    /// No library is open.
    /// </summary>
    NoLibrary,

    /// <summary>
    /// Another backup of the library runs.
    /// </summary>
    AlreadyRunning,

    /// <summary>
    /// The folder can't be found or created, or its drive was removed.
    /// </summary>
    FolderNotFound,

    /// <summary>
    /// The app can't write to the folder.
    /// </summary>
    NotWritable,

    /// <summary>
    /// The drive is full, or has too little room.
    /// </summary>
    NoSpace,

    /// <summary>
    /// The finished backup didn't pass its check, or the library's database is damaged.
    /// </summary>
    CheckFailed,
}

/// <summary>
/// The result of <see cref="BackUpLibraryCommand"/>.
/// </summary>
/// <param name="Backup">The backup, or <c>null</c> when it wasn't made.</param>
/// <param name="Failure">Why it wasn't made, or <c>null</c>.</param>
/// <param name="MissingBytes">How much more room the drive needs, when the failure is <see cref="BackUpLibraryFailure.NoSpace"/> and it's known.</param>
public sealed record BackUpLibraryResult(LibraryBackupFile? Backup, BackUpLibraryFailure? Failure = null, long? MissingBytes = null)
{
    /// <summary>
    /// Gets a value indicating whether the backup was made.
    /// </summary>
    public bool Succeeded => Backup is not null;
}
