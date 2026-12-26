using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;

/// <summary>
/// The file work of restoring a library (E02-S09-T02): from a <c>.mfcbackup</c> file, one of the app's own <c>.db</c>
/// copies, or data an earlier restore replaced. What a restore replaces is kept in the library's backups folder, in
/// <c>before-restore-&lt;time&gt;</c> (D1016).
/// </summary>
public interface ILibraryRestoreFiles
{
    /// <summary>
    /// Reads what a file says it is, without checking its content. It's only read.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What the file is, without the sizes.</returns>
    /// <exception cref="IOException">The file can't be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file can't be read.</exception>
    Task<RestoreSource> IdentifyAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks a file the user wants to restore. It's only read.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="library">The library it would replace, or <c>null</c> for a new one.</param>
    /// <param name="progress">Receives the part done, 0 to 1, or <c>null</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What the file is.</returns>
    /// <exception cref="IOException">The file can't be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file can't be read.</exception>
    Task<RestoreSource> InspectAsync(string path, LibraryLayout? library, IProgress<double>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Unpacks a backup next to the data of a library, which may be open, and checks it.
    /// </summary>
    /// <param name="path">The backup.</param>
    /// <param name="library">The library to replace.</param>
    /// <param name="libraryId">Its ID. A backup of another library is refused.</param>
    /// <param name="leaveOutUnfinishedJobs">Job types whose unfinished jobs aren't restored.</param>
    /// <param name="progress">Receives the part done, 0 to 1, or <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels it, which leaves nothing behind.</param>
    /// <returns>The data, for <see cref="ReplaceAsync"/> or <see cref="DiscardAsync"/>.</returns>
    /// <exception cref="LibraryRestoreException">It can't be restored. Nothing is left behind.</exception>
    Task<PreparedRestore> PrepareAsync(
        string path,
        LibraryLayout library,
        Id<Library> libraryId,
        IReadOnlyList<string> leaveOutUnfinishedJobs,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts prepared data in place of a closed library's and keeps the replaced database, covers and search pictures.
    /// When a step fails, or the app stops in the middle, the files go back as they were, at the latest when the library
    /// is opened. Without covers in the backup (the app's own copies), the present ones stay in use.
    /// </summary>
    /// <param name="prepared">From <see cref="PrepareAsync"/>.</param>
    /// <returns>The kept data.</returns>
    /// <exception cref="LibraryOpenException">The library is in use, or its folder can't be written.</exception>
    /// <exception cref="IOException">The files couldn't be moved.</exception>
    /// <exception cref="UnauthorizedAccessException">The files couldn't be moved.</exception>
    Task<KeptLibraryData> ReplaceAsync(PreparedRestore prepared);

    /// <summary>
    /// Puts kept data back in place of a closed library's, and keeps what it replaces the same way.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="kept">From <see cref="GetKept"/>.</param>
    /// <returns>The data it replaced.</returns>
    /// <exception cref="LibraryOpenException">The library is in use, or its folder can't be written.</exception>
    /// <exception cref="IOException">The files couldn't be moved.</exception>
    /// <exception cref="UnauthorizedAccessException">The files couldn't be moved.</exception>
    Task<KeptLibraryData> UndoAsync(LibraryLayout library, KeptLibraryData kept);

    /// <summary>
    /// Turns <see cref="ReplaceAsync"/> or <see cref="UndoAsync"/> back when the library doesn't open with the new data.
    /// </summary>
    /// <param name="library">The library, which must be closed.</param>
    /// <param name="replaced">The data to put back.</param>
    /// <param name="returnTo">After an undo, the kept data it came from; <c>null</c> deletes the data that doesn't open.</param>
    /// <returns>A task that completes when the data is back.</returns>
    /// <exception cref="LibraryOpenException">The library is in use, or its folder can't be written.</exception>
    /// <exception cref="IOException">The files couldn't be moved.</exception>
    /// <exception cref="UnauthorizedAccessException">The files couldn't be moved.</exception>
    Task PutBackAsync(LibraryLayout library, KeptLibraryData replaced, KeptLibraryData? returnTo = null);

    /// <summary>
    /// Deletes prepared data that isn't used, or what is left of it.
    /// </summary>
    /// <param name="prepared">From <see cref="PrepareAsync"/>.</param>
    /// <returns>A task that completes when it's deleted. It doesn't throw; the clean-up tries again.</returns>
    Task DiscardAsync(PreparedRestore prepared);

    /// <summary>
    /// Lists the data that restores of a library replaced, newest first.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <returns>The kept data.</returns>
    IReadOnlyList<KeptLibraryData> GetKept(LibraryLayout library);

    /// <summary>
    /// Gets where the library's database is, also when a restore couldn't put everything back.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <returns>The full path.</returns>
    string FindDatabase(LibraryLayout library);

    /// <summary>
    /// Deletes what restores and undone imports kept longer than a period. A database is checked first: a damaged one stays
    /// for good, as <c>library-damaged-&lt;time&gt;.db</c> (D449).
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="period">How long it's kept.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when it's done. A file that can't be deleted stays for the next time.</returns>
    Task DeleteExpiredAsync(LibraryLayout library, TimeSpan period, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes what a restore the app didn't survive had unpacked. No restore of the library may be running.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <returns>A task that completes when it's done.</returns>
    Task DeleteUnfinishedAsync(LibraryLayout library);

    /// <summary>
    /// Unpacks a backup as a new library folder, which gets its name last.
    /// </summary>
    /// <param name="path">The backup.</param>
    /// <param name="parentDirectory">The folder the library folder goes in, which is created.</param>
    /// <param name="name">The library's name.</param>
    /// <param name="leaveOutUnfinishedJobs">Job types whose unfinished jobs aren't restored.</param>
    /// <param name="progress">Receives the part done, 0 to 1, or <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels it, which leaves nothing behind.</param>
    /// <returns>The library folder.</returns>
    /// <exception cref="LibraryRestoreException">It wasn't restored. Nothing is left behind.</exception>
    Task<string> CreateLibraryAsync(
        string path,
        string parentDirectory,
        string name,
        IReadOnlyList<string> leaveOutUnfinishedJobs,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// What a file is that the user wants to restore.
/// </summary>
public enum RestoreSourceState
{
    /// <summary>
    /// It can be restored. An older one is updated when the library opens.
    /// </summary>
    Ok,

    /// <summary>
    /// Not a library backup.
    /// </summary>
    NotABackup,

    /// <summary>
    /// A metadata package (<c>.mfcpkg</c>), which is imported, not restored.
    /// </summary>
    MetadataPackage,

    /// <summary>
    /// A library backup that is damaged.
    /// </summary>
    Damaged,

    /// <summary>
    /// Made by a newer version of the app.
    /// </summary>
    NewerVersion,

    /// <summary>
    /// It can't be read now, e.g. because another program uses it or its drive is gone. It may be sound.
    /// </summary>
    NotReadable,
}

/// <summary>
/// A file the user wants to restore.
/// </summary>
/// <param name="State">Whether it can be restored.</param>
/// <param name="LibraryId">The library it's of, when it could be read.</param>
/// <param name="LibraryName">The library's name when it was made.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ItemCount">The items in it, or <c>null</c> for the app's own copies.</param>
/// <param name="SchemaVersion">Its schema version.</param>
/// <param name="RequiredBytes">The room a restore needs on the library's drive.</param>
/// <param name="FreeBytes">The room there, or <c>null</c> when it isn't known.</param>
/// <param name="Problem">Technical details of a problem.</param>
public sealed record RestoreSource(
    RestoreSourceState State,
    Id<Library>? LibraryId = null,
    string? LibraryName = null,
    DateTimeOffset? CreatedAt = null,
    int? ItemCount = null,
    int SchemaVersion = 0,
    long RequiredBytes = 0,
    long? FreeBytes = null,
    string? Problem = null);

/// <summary>
/// Unpacked data that is ready to replace a library's.
/// </summary>
/// <param name="Library">The library.</param>
/// <param name="Folder">Where it is, a folder name in the backups folder.</param>
/// <param name="HasPictures">Whether the backup says which covers and search pictures there are.</param>
/// <param name="CreatedAt">When the backup was made.</param>
public sealed record PreparedRestore(LibraryLayout Library, string Folder, bool HasPictures, DateTimeOffset CreatedAt);

/// <summary>
/// Library data that a restore replaced.
/// </summary>
/// <param name="Id">Names it: its folder in the backups folder.</param>
/// <param name="DatabasePath">The database.</param>
/// <param name="KeptAt">When it was replaced.</param>
/// <param name="RestoredBackupAt">When the backup that replaced it was made, or <c>null</c> when an undo replaced it.</param>
/// <param name="SizeBytes">Its size on disk.</param>
public sealed record KeptLibraryData(string Id, string DatabasePath, DateTimeOffset KeptAt, DateTimeOffset? RestoredBackupAt, long SizeBytes);

/// <summary>
/// Why a backup couldn't be made ready.
/// </summary>
public enum LibraryRestoreProblem
{
    /// <summary>
    /// Another reason, which the inner exception has.
    /// </summary>
    Other,

    /// <summary>
    /// The backup file is gone.
    /// </summary>
    Missing,

    /// <summary>
    /// The backup file can't be read.
    /// </summary>
    NotReadable,

    /// <summary>
    /// Not a library backup.
    /// </summary>
    NotABackup,

    /// <summary>
    /// A metadata package.
    /// </summary>
    MetadataPackage,

    /// <summary>
    /// The backup is damaged.
    /// </summary>
    Damaged,

    /// <summary>
    /// Made by a newer version of the app.
    /// </summary>
    NewerVersion,

    /// <summary>
    /// A backup of another library.
    /// </summary>
    OtherLibrary,

    /// <summary>
    /// The library's drive has too little room.
    /// </summary>
    NoSpace,

    /// <summary>
    /// The library's drive is formatted with FAT32, which can't hold a database of 4 GB or more.
    /// </summary>
    FileTooLarge,

    /// <summary>
    /// The library's folder can't be written.
    /// </summary>
    NotWritable,

    /// <summary>
    /// A new library's folder exists already.
    /// </summary>
    AlreadyExists,
}

/// <summary>
/// A backup couldn't be made ready to restore.
/// </summary>
public sealed class LibraryRestoreException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryRestoreException"/> class.
    /// </summary>
    /// <param name="problem">Why.</param>
    /// <param name="message">Technical details.</param>
    /// <param name="inner">The cause.</param>
    public LibraryRestoreException(LibraryRestoreProblem problem, string message, Exception? inner = null)
        : base(message, inner) => Problem = problem;

    /// <summary>
    /// Gets why.
    /// </summary>
    public LibraryRestoreProblem Problem { get; }

    /// <summary>
    /// Gets how much more room the drive needs, when that is known.
    /// </summary>
    public long? MissingBytes { get; init; }

    /// <summary>
    /// Gets the name of the library a backup of another library is of.
    /// </summary>
    public string? LibraryName { get; init; }
}
