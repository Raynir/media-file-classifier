using System.Globalization;
using System.Text.RegularExpressions;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;

namespace MediaFileClassifier.Infrastructure.Abstractions.Libraries;

/// <summary>
/// Paths inside a library folder (E01-S03-T01). A library is a self-contained folder that can be backed up or moved
/// as a unit. See <c>docs/library-storage.md</c>.
/// <code>
/// &lt;name&gt;.mfc/
///   library.db        SQLite database; library.db-wal and library.db-shm appear while it's open (WAL mode)
///   library.lock      held open by the app instance that has the library open
///   thumbnails/xx/    thumbnail cache, &lt;item-id&gt;-256.webp and -512.webp; xx is the last two hex digits of the item ID
///   backups/          database copies, e.g. the one taken before a schema migration
///   imports/          the last imported metadata package, last.mfcpkg
/// </code>
/// </summary>
public sealed partial record LibraryLayout
{
    /// <summary>
    /// Extension of a library folder.
    /// </summary>
    private const string ReplacedTimeFormat = "yyyyMMdd-HHmmss-fff";
    public const string Extension = ".mfc";

    /// <summary>
    /// File name of the database.
    /// </summary>
    public const string DatabaseFileName = "library.db";

    /// <summary>
    /// File name of the lock file.
    /// </summary>
    public const string LockFileName = "library.lock";

    /// <summary>
    /// Folder name of the thumbnail cache.
    /// </summary>
    public const string ThumbnailsFolderName = "thumbnails";

    /// <summary>
    /// File extension of the thumbnails, which are WebP.
    /// </summary>
    public const string ThumbnailFileExtension = ".webp";

    /// <summary>
    /// Folder name of the database backups.
    /// </summary>
    public const string BackupsFolderName = "backups";

    /// <summary>
    /// Name of the folder with the custom collection covers (E11-S03, D705).
    /// </summary>
    public const string CoversFolderName = "covers";

    /// <summary>
    /// Name of the folder with the pictures of the image searches in the search history (E09-S08).
    /// </summary>
    public const string SearchImagesFolderName = "search-images";

    /// <summary>
    /// Name of the folder with the copy of the last imported library package (E07-S09).
    /// </summary>
    public const string ImportsFolderName = "imports";

    /// <summary>
    /// File name of the copy of the last imported library package.
    /// </summary>
    public const string ImportedPackageFileName = "last.mfcpkg";

    /// <summary>
    /// File name of a package copy while its import runs.
    /// </summary>
    public const string PartialImportedPackageFileName = ImportedPackageFileName + ".partial";

    /// <summary>
    /// File name of the record of import backups that no report names, in the imports folder.
    /// </summary>
    public const string PendingImportBackupsFileName = "pending-backups.txt";

    /// <summary>
    /// File name, in the backups folder, of the journal that exists while a restore swaps the library's files.
    /// </summary>
    public const string RestoreJournalFileName = "restoring.json";

    private const int PictureCopyNameLength = 32;

    private LibraryLayout(string rootDirectory) => RootDirectory = rootDirectory;

    /// <summary>
    /// Gets the library folder, e.g. <c>D:\Media\Family.mfc</c>.
    /// </summary>
    public string RootDirectory { get; }

    /// <summary>
    /// Gets the full path of the database.
    /// </summary>
    public string DatabasePath => Path.Combine(RootDirectory, DatabaseFileName);

    /// <summary>
    /// Gets the full path of the lock file.
    /// </summary>
    public string LockFilePath => Path.Combine(RootDirectory, LockFileName);

    /// <summary>
    /// Gets the thumbnail cache folder.
    /// </summary>
    public string ThumbnailsDirectory => Path.Combine(RootDirectory, ThumbnailsFolderName);

    /// <summary>
    /// Gets the database backup folder.
    /// </summary>
    public string BackupsDirectory => Path.Combine(RootDirectory, BackupsFolderName);

    /// <summary>
    /// Gets the folder with the custom collection covers, small copies of images chosen from outside the library.
    /// </summary>
    public string CoversDirectory => Path.Combine(RootDirectory, CoversFolderName);

    /// <summary>
    /// Gets the folder with the pictures of the image searches in the search history.
    /// </summary>
    public string SearchImagesDirectory => Path.Combine(RootDirectory, SearchImagesFolderName);

    /// <summary>
    /// Gets the folder with the copy of the last imported library package.
    /// </summary>
    public string ImportsDirectory => Path.Combine(RootDirectory, ImportsFolderName);

    /// <summary>
    /// Gets the copy of the last imported package, which its "Needs review" matches are merged from later.
    /// </summary>
    public string ImportedPackagePath => Path.Combine(ImportsDirectory, ImportedPackageFileName);

    /// <summary>
    /// Gets the package copy of the running import; it becomes <see cref="ImportedPackagePath"/> once the merge is saved.
    /// </summary>
    public string PartialImportedPackagePath => Path.Combine(ImportsDirectory, PartialImportedPackageFileName);

    /// <summary>
    /// Gets the record of backups made by imports that never stored a report (killed, or the report wasn't stored): one
    /// file name per line. The next successful import deletes them.
    /// </summary>
    public string PendingImportBackupsPath => Path.Combine(ImportsDirectory, PendingImportBackupsFileName);

    /// <summary>
    /// Checks whether a file name in the backups folder is one the app writes: a schema-migration backup, a kept damaged
    /// database, or a SQLite side file of either.
    /// </summary>
    /// <param name="name">The file name.</param>
    /// <returns><c>true</c> if the app writes such names.</returns>
    public static bool IsBackupFileName(string name) => BackupFileName().IsMatch(name);

    /// <summary>
    /// Gets the path of a custom cover by its file name, as stored in the collection.
    /// </summary>
    /// <param name="fileName">The file name only; a name with a folder part is refused.</param>
    /// <returns>The full path.</returns>
    /// <exception cref="ArgumentException">The name has a folder part.</exception>
    public string GetCoverPath(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (Path.GetFileName(fileName) != fileName)
        {
            throw new ArgumentException("A cover is a file name, without a folder.", nameof(fileName));
        }

        return Path.Combine(CoversDirectory, fileName);
    }

    /// <summary>
    /// Gets the path of a stored search picture by its file name, as stored in the search history.
    /// </summary>
    /// <param name="fileName">The file name only; a name with a folder part is refused.</param>
    /// <returns>The full path.</returns>
    /// <exception cref="ArgumentException">The name has a folder part.</exception>
    public string GetSearchImagePath(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (Path.GetFileName(fileName) != fileName)
        {
            throw new ArgumentException("A search picture is a file name, without a folder.", nameof(fileName));
        }

        return Path.Combine(SearchImagesDirectory, fileName);
    }

    /// <summary>
    /// Gets the layout of an existing library folder.
    /// </summary>
    /// <param name="rootDirectory">The <c>&lt;name&gt;.mfc</c> folder.</param>
    /// <returns>The layout.</returns>
    public static LibraryLayout FromDirectory(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        return new LibraryLayout(Path.GetFullPath(rootDirectory));
    }

    /// <summary>
    /// Gets the layout of a new library, <c>&lt;parent&gt;\&lt;name&gt;.mfc</c>.
    /// </summary>
    /// <param name="parentDirectory">Folder the library folder goes in.</param>
    /// <param name="name">Library name, which becomes the folder name.</param>
    /// <returns>The layout.</returns>
    /// <exception cref="ArgumentException">The name can't be a folder name.</exception>
    public static LibraryLayout For(string parentDirectory, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"'{name}' can't be used as a folder name.", nameof(name));
        }

        return FromDirectory(Path.Combine(parentDirectory, name.Trim() + Extension));
    }

    /// <summary>
    /// Gets the path of an item's thumbnail in one size (D078), e.g. <c>thumbnails/a7/&lt;item-id&gt;-256.webp</c>.
    /// Thumbnails are sharded into 256 folders by the last two hex digits of the item ID, which are random in a UUIDv7;
    /// its first digits are a timestamp and would cluster.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="size">The thumbnail size.</param>
    /// <returns>The full path of the thumbnail file.</returns>
    public string GetThumbnailPath(Id<MediaItem> itemId, ThumbnailSize size)
    {
        var id = itemId.Value.ToString();
        return Path.Combine(ThumbnailsDirectory, id[^2..], FormattableString.Invariant($"{id}-{(int)size}{ThumbnailFileExtension}"));
    }

    /// <summary>
    /// Gets the path of the cached picture of one of an item's keyframes (D227, E14-S13), e.g.
    /// <c>thumbnails/a7/&lt;item-id&gt;-frame-3.webp</c>. It sits in the item's thumbnail folder, and
    /// <see cref="KeyframeThumbnailSearchPattern"/> finds all of an item's.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="index">The keyframe's index among the item's keyframes, from 0.</param>
    /// <returns>The full path of the keyframe's picture.</returns>
    public string GetKeyframeThumbnailPath(Id<MediaItem> itemId, int index)
    {
        var id = itemId.Value.ToString();
        return Path.Combine(ThumbnailsDirectory, id[^2..], FormattableString.Invariant($"{id}-frame-{index}{ThumbnailFileExtension}"));
    }

    /// <summary>
    /// Gets the file name pattern that matches all the keyframe pictures of an item, and their temporary files, in its thumbnail folder.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <returns>The search pattern.</returns>
    public static string KeyframeThumbnailSearchPattern(Id<MediaItem> itemId) =>
        FormattableString.Invariant($"{itemId.Value}-frame-*");

    /// <summary>
    /// Gets the file name, in the backups folder, of a database that undoing a metadata import replaced.
    /// </summary>
    /// <param name="replacedAt">When it was replaced.</param>
    /// <returns>The file name.</returns>
    public static string ReplacedDatabaseName(DateTimeOffset replacedAt) =>
        string.Create(CultureInfo.InvariantCulture, $"library-replaced-{replacedAt.ToUniversalTime().ToString(ReplacedTimeFormat, CultureInfo.InvariantCulture)}.db");

    /// <summary>
    /// Reads when a database was replaced from its file name, see <see cref="ReplacedDatabaseName"/>. Its sidecar files
    /// don't count.
    /// </summary>
    /// <param name="name">The file name, without folder.</param>
    /// <param name="replacedAt">When it was replaced.</param>
    /// <returns>Whether the name is a replaced database's.</returns>
    public static bool TryParseReplacedDatabaseName(string name, out DateTimeOffset replacedAt)
    {
        ArgumentNullException.ThrowIfNull(name);

        replacedAt = default;
        var match = ReplacedFileName().Match(name);
        return match.Success && DateTimeOffset.TryParseExact(
            match.Groups["time"].Value,
            ReplacedTimeFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out replacedAt);
    }

    /// <summary>
    /// Gets the name of the folder, in the backups folder, with the library data a restore replaced (D1016): its database,
    /// custom covers and search pictures.
    /// </summary>
    /// <param name="keptAt">When it was replaced.</param>
    /// <returns>The folder name.</returns>
    public static string BeforeRestoreFolderName(DateTimeOffset keptAt) =>
        string.Create(CultureInfo.InvariantCulture, $"before-restore-{keptAt.ToUniversalTime().ToString(ReplacedTimeFormat, CultureInfo.InvariantCulture)}");

    /// <summary>
    /// Reads when library data was replaced from its folder name, see <see cref="BeforeRestoreFolderName"/>.
    /// </summary>
    /// <param name="name">The folder name only.</param>
    /// <param name="keptAt">When it was replaced.</param>
    /// <returns>Whether the name is such a folder's.</returns>
    public static bool TryParseBeforeRestoreFolderName(string name, out DateTimeOffset keptAt)
    {
        ArgumentNullException.ThrowIfNull(name);

        keptAt = default;
        var match = BeforeRestoreFolder().Match(name);
        return match.Success && DateTimeOffset.TryParseExact(
            match.Groups["time"].Value,
            ReplacedTimeFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out keptAt);
    }

    /// <summary>
    /// Checks whether a folder in the backups folder is one a restore unpacks a backup into.
    /// </summary>
    /// <param name="name">The folder name only.</param>
    /// <returns><c>true</c> if the app makes such folders.</returns>
    public static bool IsRestoringFolderName(string name) => RestoringFolder().IsMatch(name);

    [GeneratedRegex(@"^before-restore-(?<time>\d{8}-\d{6}-\d{3})$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BeforeRestoreFolder();

    [GeneratedRegex("^restoring-[0-9a-f]{32}$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex RestoringFolder();

    [GeneratedRegex(@"^library-replaced-(?<time>\d{8}-\d{6}-\d{3})\.db$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ReplacedFileName();

    [GeneratedRegex(
        @"^library-(v\d{1,9}|damaged|replaced)-\d{8}-\d{6}-\d{3}\.db(-wal|-shm|-journal)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BackupFileName();

    /// <summary>
    /// Checks whether a file name in the covers or search pictures folder is one the app writes: 32 hex digits and
    /// <c>.webp</c>, or the same with <c>.tmp</c> (a copy a crash cut short). Clean-ups delete only these, so a file
    /// the user put there stays.
    /// </summary>
    /// <param name="fileName">The file name only.</param>
    /// <returns><c>true</c> if the app wrote it.</returns>
    public static bool IsPictureCopyFileName(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var name = fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ? fileName[..^4] : fileName;
        return name.Length == PictureCopyNameLength + 5
            && name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
            && !name.AsSpan(0, PictureCopyNameLength).ContainsAnyExcept("0123456789abcdefABCDEF");
    }
}
