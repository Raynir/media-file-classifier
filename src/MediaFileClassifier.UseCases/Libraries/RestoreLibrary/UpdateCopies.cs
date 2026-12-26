using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

/// <summary>
/// Deletes the copies that updating a restored database made, when the old data is put back: they have the backup's older
/// data, but would be the library's newest backups. The backup itself is still there.
/// </summary>
/// <param name="store">Lists the copies.</param>
/// <param name="directory">The library, which must be closed.</param>
/// <param name="logger">Logger.</param>
internal sealed class UpdateCopies(ILibraryStore store, string directory, ILogger logger)
{
    private readonly HashSet<string>? before = List(store, directory, logger);

    /// <summary>
    /// Deletes the copies made since this was created. It doesn't throw.
    /// </summary>
    public void DeleteNew()
    {
        if (before is null || List(store, directory, logger) is not { } now)
        {
            return;
        }

        foreach (var path in now.Except(before, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "Couldn't delete {Path}", path);
            }
        }
    }

    private static HashSet<string>? List(ILibraryStore store, string directory, ILogger logger)
    {
        try
        {
            return store.GetBackups(directory).Select(backup => backup.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Couldn't list the backups of {Library}", directory);
            return null;
        }
    }
}
