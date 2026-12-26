using System.Globalization;
using System.Text.RegularExpressions;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;

/// <summary>
/// Names of backup files, of the temporary files while one is written, and of the entries inside.
/// </summary>
internal static partial class LibraryBackupNames
{
    private const int MaxLibraryNameLength = 100;

    // The same on every platform, so a backup made on the phone can be copied to Windows.
    private const string InvalidCharacters = "<>:\"/\\|?*";

    /// <summary>
    /// Makes the name of a backup, e.g. <c>Family photos 2026-12-24 1405 auto.mfcbackup</c>.
    /// </summary>
    /// <param name="libraryName">Name of the library.</param>
    /// <param name="createdAt">When it's made, in local time.</param>
    /// <param name="isAutomatic">Whether the schedule makes it.</param>
    /// <param name="attempt">1, or the number to add because the names before it are taken.</param>
    /// <returns>The file name.</returns>
    public static string FileName(string libraryName, DateTimeOffset createdAt, bool isAutomatic, int attempt)
    {
        var name = string.Concat(libraryName.Trim().Select(c => c < ' ' || InvalidCharacters.Contains(c, StringComparison.Ordinal) ? '_' : c));
        if (name.Length > MaxLibraryNameLength)
        {
            // Not in the middle of a surrogate pair.
            name = name[..(char.IsHighSurrogate(name[MaxLibraryNameLength - 1]) ? MaxLibraryNameLength - 1 : MaxLibraryNameLength)].TrimEnd();
        }

        var time = createdAt.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture);
        var number = attempt > 1 ? string.Create(CultureInfo.InvariantCulture, $" ({attempt})") : string.Empty;
        return $"{name} {time}{(isAutomatic ? " auto" : string.Empty)}{number}{LibraryBackupFormat.Extension}";
    }

    /// <summary>
    /// Makes the names of the temporary files of one backup: the unfinished backup, and the database copy it packs.
    /// </summary>
    /// <param name="libraryId">The library.</param>
    /// <returns>The file names.</returns>
    public static (string Backup, string Database) PartialNames(Id<Library> libraryId)
    {
        var stem = $"mfcbackup-{libraryId.Value:N}-{Guid.NewGuid():N}";
        return (stem + ".partial", stem + ".db.partial");
    }

    /// <summary>
    /// Finds the stem of a temporary file, so the files of one backup are found together.
    /// </summary>
    /// <param name="name">A file name.</param>
    /// <param name="libraryId">The library.</param>
    /// <returns>The stem, or <c>null</c> if it isn't a temporary file of a backup of this library.</returns>
    public static string? PartialStem(string name, Id<Library> libraryId)
    {
        var match = PartialName().Match(name);
        return match.Success && match.Groups["id"].Value.Equals(libraryId.Value.ToString("N"), StringComparison.OrdinalIgnoreCase)
            ? match.Groups["stem"].Value
            : null;
    }

    /// <summary>
    /// Checks whether an entry is a file of a library folder that a backup may hold. Only these are unpacked, so a
    /// prepared file can't write anywhere else.
    /// </summary>
    /// <param name="entry">The entry's name, with <c>/</c> separators.</param>
    /// <returns><c>true</c> for the database, a cover, a search picture or a thumbnail.</returns>
    public static bool IsLibraryFile(string entry)
    {
        if (entry == LibraryLayout.DatabaseFileName)
        {
            return true;
        }

        var parts = entry.Split('/');
        return parts switch
        {
            [LibraryLayout.CoversFolderName or LibraryLayout.SearchImagesFolderName, var name] => IsPicture(name),
            [LibraryLayout.ThumbnailsFolderName, var shard, var name] => LibraryFiles.IsThumbnailShard(shard) && IsThumbnail(name),
            _ => false,
        };
    }

    /// <summary>
    /// Checks whether a file in the covers or search pictures folder is a finished picture.
    /// </summary>
    /// <param name="name">The file name.</param>
    /// <returns><c>false</c> for a temporary file or one the app didn't write.</returns>
    public static bool IsPicture(string name) => LibraryFiles.IsPictureCopyFile(name) && !IsTemporary(name);

    /// <summary>
    /// Checks whether a file in a thumbnail folder is a finished thumbnail.
    /// </summary>
    /// <param name="name">The file name.</param>
    /// <returns><c>false</c> for a temporary file or one the app didn't write.</returns>
    public static bool IsThumbnail(string name) => LibraryFiles.IsThumbnailFile(name) && !IsTemporary(name);

    private static bool IsTemporary(string name) => name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(
        @"^(?<stem>mfcbackup-(?<id>[0-9a-f]{32})-[0-9a-f]{32})(\.db)?\.partial(-journal|-wal|-shm)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PartialName();
}
