using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.DataAccess.Libraries;

/// <summary>
/// The folders a restore makes in a library's backups folder, and new library folders it unpacks. They are deleted file by
/// file, by the names the app writes (<see cref="LibraryFiles"/>), and never followed through a link, so anything else
/// in them stays.
/// </summary>
internal static partial class RestoreFolders
{
    /// <summary>
    /// Name of the file in a <c>before-restore-…</c> folder that says what was restored.
    /// </summary>
    public const string InfoFileName = "restore.json";

    /// <summary>
    /// Deletes every folder a restore made in a library, for deleting the library.
    /// </summary>
    /// <param name="layout">The library.</param>
    /// <param name="logger">Logger.</param>
    /// <returns>How many couldn't be deleted.</returns>
    public static int DeleteAll(LibraryLayout layout, ILogger logger) => List(
            layout,
            name => LibraryLayout.IsRestoringFolderName(name) || LibraryLayout.TryParseBeforeRestoreFolderName(name, out _))
        .Count(folder => !TryDelete(folder, logger));

    /// <summary>
    /// Lists folders in a library's backups folder.
    /// </summary>
    /// <param name="layout">The library.</param>
    /// <param name="isMatch">Picks them by name.</param>
    /// <returns>Their full paths; links are left out.</returns>
    public static IReadOnlyList<string> List(LibraryLayout layout, Func<string, bool> isMatch)
    {
        try
        {
            return
            [
                .. new DirectoryInfo(layout.BackupsDirectory).EnumerateDirectories()
                    .Where(folder => isMatch(folder.Name) && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    .Select(folder => folder.FullName),
            ];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Deletes the app's files in a folder with the layout of a library folder, then the folder if it's empty. The database
    /// goes first, so what a failure leaves is never taken for a whole library.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="logger">Logger.</param>
    /// <returns><c>true</c> when the folder is gone.</returns>
    public static bool TryDelete(string folder, ILogger logger)
    {
        if (!Directory.Exists(folder))
        {
            return true;
        }

        try
        {
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }

            foreach (var name in LibraryFiles.DatabaseFileNames)
            {
                File.Delete(Path.Combine(folder, name));
            }

            File.Delete(Path.Combine(folder, LibraryLayout.LockFileName));
            File.Delete(Path.Combine(folder, InfoFileName));
            DeleteFiles(Path.Combine(folder, LibraryLayout.CoversFolderName), LibraryFiles.IsPictureCopyFile);
            DeleteFiles(Path.Combine(folder, LibraryLayout.SearchImagesFolderName), LibraryFiles.IsPictureCopyFile);
            var thumbnails = Path.Combine(folder, LibraryLayout.ThumbnailsFolderName);
            if (IsPlainFolder(thumbnails))
            {
                foreach (var shard in Directory.GetDirectories(thumbnails).Where(shard => LibraryFiles.IsThumbnailShard(Path.GetFileName(shard))))
                {
                    DeleteFiles(shard, LibraryFiles.IsThumbnailFile);
                }

                DeleteIfEmpty(thumbnails);
            }

            DeleteIfEmpty(folder);
            return !Directory.Exists(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogNotDeleted(logger, exception, folder);
            return false;
        }
    }

    /// <summary>
    /// Writes a file's data to the disk itself, so a power cut after the swap doesn't leave a hollow database.
    /// </summary>
    /// <param name="path">The file.</param>
    public static void FlushToDisk(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>
    /// Deletes a folder if nothing is in it.
    /// </summary>
    /// <param name="folder">The folder.</param>
    public static void DeleteIfEmpty(string folder)
    {
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }
    }

    private static bool IsPlainFolder(string folder) =>
        Directory.Exists(folder) && !File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint);

    private static void DeleteFiles(string folder, Func<string, bool> isKnown)
    {
        if (!IsPlainFolder(folder))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(folder).Where(file => isKnown(Path.GetFileName(file))))
        {
            File.Delete(file);
        }

        DeleteIfEmpty(folder);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete {Folder}")]
    private static partial void LogNotDeleted(ILogger logger, Exception exception, string folder);
}
