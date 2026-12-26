using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;

/// <summary>
/// Writes, lists, checks and unpacks library backups (<c>.mfcbackup</c>, D1013). The app's own <c>.db</c> copies in a
/// library's <c>backups/</c> folder are <see cref="ILibraryStore"/>'s.
/// </summary>
public interface ILibraryBackupFiles
{
    /// <summary>
    /// Backs up an open library to a new file. Reads and writes carry on meanwhile; the backup holds the state of the
    /// moment it started. It's written under a temporary name, checked, and renamed last, so a <c>.mfcbackup</c> file is
    /// always complete. Only one backup of a library may run at a time: a new one removes what a killed one left.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="options">What to write and where.</param>
    /// <param name="progress">Receives the progress on the writer's thread, or <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the backup, which leaves nothing behind.</param>
    /// <returns>The backup.</returns>
    /// <exception cref="LibraryBackupException">The backup wasn't made. Nothing is left behind.</exception>
    Task<LibraryBackupFile> WriteAsync(
        IOpenLibrary library,
        LibraryBackupOptions options,
        IProgress<LibraryBackupProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the backups directly in a folder from their info parts, newest first. Backups of a newer version whose info
    /// part can be read are listed too; damaged files and other kinds of files aren't.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="libraryId">Only the backups of this library, or <c>null</c> for all.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The backups, or <c>null</c> when the folder can't be read, e.g. its drive isn't connected.</returns>
    Task<IReadOnlyList<LibraryBackupFile>?> ListAsync(string folder, Id<Library>? libraryId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the info part only. It takes a few kilobytes of any size of backup and doesn't check the contents.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The info part, or why there's none.</returns>
    /// <exception cref="IOException">The file can't be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file can't be read.</exception>
    Task<LibraryBackupReading> ReadInfoAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks that a backup is whole: every part is there and matches its checksum.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="progress">Receives the part done, 0 to 1, or <c>null</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result.</returns>
    /// <exception cref="IOException">The file can't be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file can't be read.</exception>
    Task<LibraryBackupReading> CheckAsync(string path, IProgress<double>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Unpacks a backup into a folder with the layout of a library folder (<see cref="LibraryLayout"/>), checking every
    /// part as <see cref="CheckAsync"/> does. On any result but <see cref="LibraryBackupState.Ok"/>, on a failure and when
    /// cancelled, the caller removes what was written.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="destinationDirectory">The folder, which is created. Existing files aren't replaced.</param>
    /// <param name="progress">Receives the part done, 0 to 1, or <c>null</c>.</param>
    /// <param name="skip">Names files that are checked but not unpacked, by their path in the library folder with <c>/</c>, or <c>null</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result.</returns>
    /// <exception cref="IOException">A file can't be read or written, or exists.</exception>
    /// <exception cref="UnauthorizedAccessException">A file can't be read or written.</exception>
    Task<LibraryBackupReading> ExtractAsync(
        string path,
        string destinationDirectory,
        IProgress<double>? progress = null,
        Func<string, bool>? skip = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds up what <see cref="ExtractAsync"/> would write.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="skip">The files that aren't unpacked, as for <see cref="ExtractAsync"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The bytes; 0 for a file that isn't a whole archive, which the check says.</returns>
    /// <exception cref="IOException">The file can't be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file can't be read.</exception>
    Task<long> MeasureAsync(string path, Func<string, bool>? skip = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds up what a backup of an open library would hold, the way <see cref="WriteAsync"/> counts the space it needs.
    /// </summary>
    /// <param name="library">The open library.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sizes; nothing is written.</returns>
    Task<LibraryBackupEstimate> EstimateAsync(IOpenLibrary library, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes an automatic backup for good. It reads the info part again first, so a file that was put in its place, a
    /// manual backup, another library's, and one this version can't read all stay.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="libraryId">The library it must be of.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>false</c> when it wasn't deleted: it's another kind of file, it's in use, or it's write-protected.</returns>
    Task<bool> DeleteAutomaticAsync(string path, Id<Library> libraryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tells whether the drive or network share a folder is on is there; the folder itself may be missing.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> when it is.</returns>
    Task<bool> IsDriveConnectedAsync(string folder, CancellationToken cancellationToken = default);
}

/// <summary>
/// How big a backup of a library would be.
/// </summary>
/// <param name="DatabaseBytes">The used part of the database.</param>
/// <param name="PictureBytes">The custom covers and search pictures.</param>
/// <param name="ThumbnailBytes">The thumbnails, when they're included.</param>
public sealed record LibraryBackupEstimate(long DatabaseBytes, long PictureBytes, long ThumbnailBytes)
{
    /// <summary>
    /// Gets about how big the backup gets.
    /// </summary>
    /// <param name="includeThumbnails">Whether the thumbnails go in.</param>
    /// <returns>The bytes, before compression.</returns>
    public long SizeBytes(bool includeThumbnails) => DatabaseBytes + PictureBytes + (includeThumbnails ? ThumbnailBytes : 0);

    /// <summary>
    /// Gets the free space making it needs: the database is copied next to the backup first.
    /// </summary>
    /// <param name="includeThumbnails">Whether the thumbnails go in.</param>
    /// <returns>The bytes.</returns>
    public long RequiredBytes(bool includeThumbnails) => SizeBytes(includeThumbnails) + DatabaseBytes;
}

/// <summary>
/// What a backup holds and where it goes.
/// </summary>
/// <param name="Folder">The folder, which is created when it's missing.</param>
/// <param name="IncludeThumbnails">Whether to include the thumbnails, which the app can make again.</param>
/// <param name="IsAutomatic">Whether the schedule makes it.</param>
/// <param name="LeaveOutUnfinishedJobs">Job types whose unfinished jobs the backup leaves out, so a restore doesn't start them again.</param>
public sealed record LibraryBackupOptions(
    string Folder,
    bool IncludeThumbnails,
    bool IsAutomatic,
    IReadOnlyList<string> LeaveOutUnfinishedJobs);

/// <summary>
/// How far a backup is.
/// </summary>
/// <param name="Stage">The step.</param>
/// <param name="Fraction">The part of the step done, 0 to 1, or <c>null</c> when it isn't known.</param>
public sealed record LibraryBackupProgress(LibraryBackupStage Stage, double? Fraction);

/// <summary>
/// A step of a backup, in order.
/// </summary>
public enum LibraryBackupStage
{
    /// <summary>
    /// Copying the database. The fraction is estimated from the size of the copy.
    /// </summary>
    CopyingDatabase,

    /// <summary>
    /// Writing the backup file.
    /// </summary>
    Packing,

    /// <summary>
    /// Checking the finished file.
    /// </summary>
    Checking,
}

/// <summary>
/// Why a backup wasn't made.
/// </summary>
public enum LibraryBackupProblem
{
    /// <summary>
    /// Another reason, which the inner exception has.
    /// </summary>
    Other,

    /// <summary>
    /// The folder can't be found or created, or its drive was removed.
    /// </summary>
    FolderNotFound,

    /// <summary>
    /// The app can't write to the folder.
    /// </summary>
    NotWritable,

    /// <summary>
    /// The drive is full, or has too little room for the backup.
    /// </summary>
    NoSpace,

    /// <summary>
    /// The finished backup didn't pass its check, or the library's database is damaged.
    /// </summary>
    CheckFailed,
}

/// <summary>
/// A backup wasn't made.
/// </summary>
public sealed class LibraryBackupException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryBackupException"/> class.
    /// </summary>
    /// <param name="problem">Why.</param>
    /// <param name="message">Technical details.</param>
    /// <param name="inner">The cause.</param>
    public LibraryBackupException(LibraryBackupProblem problem, string message, Exception? inner = null)
        : base(message, inner) => Problem = problem;

    /// <summary>
    /// Gets why the backup wasn't made.
    /// </summary>
    public LibraryBackupProblem Problem { get; }

    /// <summary>
    /// Gets how much more room the drive needs, when that is known.
    /// </summary>
    public long? MissingBytes { get; init; }
}
