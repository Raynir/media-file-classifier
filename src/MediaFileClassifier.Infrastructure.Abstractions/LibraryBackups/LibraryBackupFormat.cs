namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;

/// <summary>
/// Constants of the library backup file (D1013). See <c>docs/library-backup-format.md</c>.
/// </summary>
public static class LibraryBackupFormat
{
    /// <summary>
    /// Extension of a library backup.
    /// </summary>
    public const string Extension = ".mfcbackup";

    /// <summary>
    /// The value of <c>format</c> in the info part.
    /// </summary>
    public const string Name = "mfcbackup";

    /// <summary>
    /// The format version this build writes, and the newest it reads.
    /// </summary>
    public const int Version = 1;

    /// <summary>
    /// The info part. It's the first entry and stored without compression, so it is read without opening the archive.
    /// </summary>
    public const string InfoEntry = "info.json";

    /// <summary>
    /// The checksums part, the last entry: SHA-256 of every other entry.
    /// </summary>
    public const string ChecksumsEntry = "checksums.sha256";
}
