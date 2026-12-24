using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;

namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;

/// <summary>
/// The info part of a library backup.
/// </summary>
/// <param name="FormatVersion">Version of the file format.</param>
/// <param name="LibraryId">The library the backup is of (D1015).</param>
/// <param name="LibraryName">Its name when the backup was made.</param>
/// <param name="CreatedAt">When the backup was made, with the local offset.</param>
/// <param name="AppVersion">Version of the app that made it.</param>
/// <param name="SchemaVersion">Schema version of the database.</param>
/// <param name="ItemCount">Items in the library, without the removed ones.</param>
/// <param name="DatabaseBytes">Size of the database.</param>
/// <param name="IsAutomatic">Whether the schedule made it, not the user (D1019).</param>
/// <param name="HasThumbnails">Whether it holds the thumbnails.</param>
public sealed record LibraryBackupInfo(
    int FormatVersion,
    Id<Library> LibraryId,
    string LibraryName,
    DateTimeOffset CreatedAt,
    string AppVersion,
    int SchemaVersion,
    int ItemCount,
    long DatabaseBytes,
    bool IsAutomatic,
    bool HasThumbnails);

/// <summary>
/// A library backup on disk.
/// </summary>
/// <param name="Path">Full path.</param>
/// <param name="SizeBytes">Size of the file.</param>
/// <param name="Info">Its info part.</param>
public sealed record LibraryBackupFile(string Path, long SizeBytes, LibraryBackupInfo Info);

/// <summary>
/// What a file turned out to be.
/// </summary>
public enum LibraryBackupState
{
    /// <summary>
    /// A backup this app can read.
    /// </summary>
    Ok,

    /// <summary>
    /// Not a library backup.
    /// </summary>
    NotABackup,

    /// <summary>
    /// A backup that is cut short or changed.
    /// </summary>
    Damaged,

    /// <summary>
    /// A backup from a newer app: the file format or the database schema is newer than this build knows.
    /// </summary>
    NewerVersion,
}

/// <summary>
/// The result of reading or checking a backup.
/// </summary>
/// <param name="State">What the file is.</param>
/// <param name="Info">The info part, when it could be read. A newer version may have one too.</param>
/// <param name="Problem">Technical details for the log, when the state isn't <see cref="LibraryBackupState.Ok"/>.</param>
public sealed record LibraryBackupReading(LibraryBackupState State, LibraryBackupInfo? Info = null, string? Problem = null);
