using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

/// <summary>
/// Deletes a library's older automatic backups after a new one was made (D1019, MFC-368). What a file is comes from its
/// info part, never from its name: manual backups, other libraries' backups and files that can't be read stay, and so do
/// backups of a newer app version and those dated in the future, made while a clock was wrong. These aren't counted either.
/// </summary>
/// <param name="files">Lists and deletes the backups.</param>
/// <param name="choice">Tells whether the user is choosing a backup to restore, when nothing is deleted.</param>
/// <param name="logger">Logger.</param>
public sealed partial class AutomaticBackupPruner(ILibraryBackupFiles files, RestoreChoice choice, ILogger<AutomaticBackupPruner> logger)
{
    /// <summary>
    /// Deletes what is over the limit. A file that can't be deleted is left for the next time.
    /// </summary>
    /// <param name="made">The automatic backup just made, which always stays and counts as the newest.</param>
    /// <param name="keepLast">How many automatic backups stay, with <paramref name="made"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>How many files were deleted.</returns>
    public async Task<int> PruneAsync(LibraryBackupFile made, int keepLast, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(made);

        var keep = Math.Clamp(keepLast, AutomaticBackupOptions.MinKeepLast, AutomaticBackupOptions.MaxKeepLast);
        var id = made.Info.LibraryId;
        if (Path.GetDirectoryName(made.Path) is not { Length: > 0 } folder
            || await files.ListAsync(folder, id, cancellationToken).ConfigureAwait(false) is not { } listed)
        {
            return 0;
        }

        // The one just made must be among them, or the list isn't of the folder it went to.
        var automatic = listed.Where(backup => CanBePruned(backup.Info, made.Info)).ToList();
        if (automatic.RemoveAll(backup => string.Equals(backup.Path, made.Path, StringComparison.OrdinalIgnoreCase)) == 0)
        {
            LogNotFound(made.Path);
            return 0;
        }

        var deleted = 0;
        foreach (var backup in automatic.OrderByDescending(backup => backup.Info.CreatedAt).Skip(keep - 1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (choice.IsOpen)
            {
                // It may be the one the user is about to restore. The next backup deletes it.
                break;
            }

            if (await files.DeleteAutomaticAsync(backup.Path, id, cancellationToken).ConfigureAwait(false))
            {
                deleted++;
            }
        }

        return deleted;
    }

    private static bool CanBePruned(LibraryBackupInfo info, LibraryBackupInfo made) =>
        info.IsAutomatic
        && info.LibraryId == made.LibraryId
        && info.CreatedAt - made.CreatedAt <= BackupSchedule.ClockTolerance
        && info.FormatVersion <= LibraryBackupFormat.Version
        && info.SchemaVersion <= Library.CurrentSchemaVersion;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Didn't delete older automatic backups: {Path} isn't in the list of its folder")]
    private partial void LogNotFound(string path);
}
