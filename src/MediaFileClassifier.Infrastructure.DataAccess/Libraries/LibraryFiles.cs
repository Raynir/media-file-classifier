using System.Text.RegularExpressions;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.Infrastructure.DataAccess.Libraries;

/// <summary>
/// The files the app writes into a library folder (D077, D078, E02-S06), by exact name, so deleting a library
/// (E02-S07) removes those and nothing else. A file the app starts writing under a new name must be added here.
/// <code>
/// &lt;name&gt;.mfc/
///   library.db, library.db-wal, library.db-shm, library.db-journal, library.db.restoring
///   library.lock
///   thumbnails/&lt;2 hex digits&gt;/&lt;item-id&gt;-&lt;size&gt;.webp, &lt;item-id&gt;-frame-&lt;n&gt;.webp, and either with .&lt;32 hex&gt;.tmp
///   backups/library-v&lt;n&gt;-&lt;time&gt;.db, library-damaged-&lt;time&gt;.db, and either with -wal, -shm or -journal
///   backups/library-replaced-&lt;time&gt;.db, with the same side files; restoring.json, restoring.json.tmp
///   backups/before-restore-&lt;time&gt;/ and backups/restoring-&lt;32 hex&gt;/: restore.json, library.db and its side files, and
///     covers/, search-images/ and thumbnails/ as here
///   imports/last.mfcpkg, last.mfcpkg.partial, and either with -wal, -shm or -journal; pending-backups.txt, pending-backups.txt.partial
///   covers/&lt;32 hex&gt;.webp, and with .tmp
///   search-images/&lt;32 hex&gt;.webp, and with .tmp
/// </code>
/// Names are compared ignoring case, as Windows does.
/// </summary>
internal static partial class LibraryFiles
{
    /// <summary>
    /// Gets the names of the library's own files directly in the library folder. The lock file isn't one of them: it's
    /// held while the rest are deleted, and goes last.
    /// </summary>
    public static IReadOnlyList<string> DatabaseFileNames { get; } =
    [
        LibraryLayout.DatabaseFileName,
        LibraryLayout.DatabaseFileName + "-wal",
        LibraryLayout.DatabaseFileName + "-shm",
        LibraryLayout.DatabaseFileName + "-journal",

        // The copy that restores up to 1.8.0 put next to the database; a crash could leave it.
        LibraryLayout.DatabaseFileName + ".restoring",
    ];

    /// <summary>
    /// Checks whether a folder in <c>thumbnails/</c> is one of the app's shard folders.
    /// </summary>
    /// <param name="name">The folder name.</param>
    /// <returns><c>true</c> for two hex digits.</returns>
    public static bool IsThumbnailShard(string name) => ThumbnailShardName().IsMatch(name);

    /// <summary>
    /// Checks whether a file in a thumbnail shard folder is an item thumbnail, a keyframe picture, or the temporary file
    /// of either.
    /// </summary>
    /// <param name="name">The file name.</param>
    /// <returns><c>true</c> if the app wrote it.</returns>
    public static bool IsThumbnailFile(string name) => ThumbnailFileName().IsMatch(name);

    /// <summary>
    /// Checks whether a file in <c>backups/</c> is a schema-migration backup or a kept damaged database, or one of their
    /// SQLite side files.
    /// </summary>
    /// <param name="name">The file name.</param>
    /// <returns><c>true</c> if the app wrote it.</returns>
    public static bool IsBackupFile(string name) => LibraryLayout.IsBackupFileName(name)
        || name.Equals(LibraryReplacement.JournalFileName, StringComparison.OrdinalIgnoreCase)
        || name.Equals(LibraryReplacement.JournalTemporaryFileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Checks whether a file in <c>imports/</c> is the copy of the last imported package, the one of an unfinished import,
    /// a SQLite side file of either, or the record of backups left by killed imports.
    /// </summary>
    /// <param name="name">The file name.</param>
    /// <returns><c>true</c> if the app wrote it.</returns>
    public static bool IsImportFile(string name) => ImportFileName().IsMatch(name);

    /// <summary>
    /// Checks whether a file in <c>covers/</c> or <c>search-images/</c> is a picture copy the app stored, or its
    /// temporary file. Both folders use the same names.
    /// </summary>
    /// <param name="name">The file name.</param>
    /// <returns><c>true</c> if the app wrote it.</returns>
    public static bool IsPictureCopyFile(string name) => LibraryLayout.IsPictureCopyFileName(name);

    [GeneratedRegex(@"^[0-9a-f]{2}$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ThumbnailShardName();

    [GeneratedRegex(
        @"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}-(\d{1,5}|frame-\d{1,9})\.webp(\.[0-9a-f]{32}\.tmp)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ThumbnailFileName();

    [GeneratedRegex(@"^(last\.mfcpkg(\.partial)?(-wal|-shm|-journal)?|pending-backups\.txt(\.partial)?)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ImportFileName();
}
