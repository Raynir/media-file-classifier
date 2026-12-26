using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;

/// <summary>
/// Deleting what restores and undone imports replaced (D979, D1016, MFC-1196). Only names the app gives count, and a
/// damaged database is never deleted.
/// </summary>
internal sealed partial class LibraryRestoreFiles
{
    private static readonly string[] SideFiles = ["-wal", "-shm", "-journal"];

    /// <inheritdoc />
    public Task DeleteExpiredAsync(LibraryLayout library, TimeSpan period, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);

        return Task.Run(() => DeleteExpiredCoreAsync(library, period, cancellationToken), cancellationToken);
    }

    private async Task DeleteExpiredCoreAsync(LibraryLayout library, TimeSpan period, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(library.BackupsDirectory) || LibraryReplacement.IsPending(library))
        {
            return;
        }

        var now = timeProvider.GetUtcNow();
        foreach (var folder in RestoreFolders.List(library, name => LibraryLayout.TryParseBeforeRestoreFolderName(name, out _)))
        {
            var name = Path.GetFileName(folder);
            var database = Path.Combine(folder, LibraryLayout.DatabaseFileName);
            if (!LibraryLayout.TryParseBeforeRestoreFolderName(name, out var keptAt) || now < keptAt + period)
            {
                if (!File.Exists(database))
                {
                    // An undo moved the data out.
                    DeleteEmptied(library, name);
                }

                continue;
            }

            // Once a damaged database is moved out, its pictures are deleted like those of the others.
            if ((!File.Exists(database)
                    || await IsSoundAsync(library, database, keptAt, cancellationToken).ConfigureAwait(false)
                    || !File.Exists(database))
                && RestoreFolders.TryDelete(folder, logger))
            {
                LogExpiredDeleted(folder);
            }
        }

        // With the side files, so one that couldn't be deleted after its database is found again.
        var databases = Directory.GetFiles(library.BackupsDirectory, "library-replaced-*")
            .Select(path => Array.Find(SideFiles, suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) is { } side ? path[..^side.Length] : path)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var database in databases)
        {
            if (LibraryLayout.TryParseReplacedDatabaseName(Path.GetFileName(database), out var replacedAt)
                && now >= replacedAt + period
                && (!File.Exists(database) || await IsSoundAsync(library, database, replacedAt, cancellationToken).ConfigureAwait(false)))
            {
                DeleteReplaced(database);
            }
        }
    }

    // A damaged one is renamed, so it's neither offered nor checked again.
    private async Task<bool> IsSoundAsync(LibraryLayout library, string database, DateTimeOffset keptAt, CancellationToken cancellationToken)
    {
        var check = await store.CheckBackupAsync(database, cancellationToken).ConfigureAwait(false);
        if (check.IsOk)
        {
            return true;
        }

        if (check.CouldNotRun)
        {
            // It may be sound. The next clean-up looks again.
            LogNotChecked(database, string.Join(" | ", check.Problems));
            return false;
        }

        try
        {
            var damaged = Path.Combine(library.BackupsDirectory, LibraryStore.DamagedDatabaseName(keptAt));
            if (File.Exists(damaged))
            {
                return false;
            }

            // The WAL first: with the database gone from here, it would never be moved again.
            var hasWal = File.Exists(database + "-wal");
            if (hasWal)
            {
                File.Move(database + "-wal", damaged + "-wal", overwrite: true);
            }

            try
            {
                File.Move(database, damaged);
            }
            catch (Exception exception) when (hasWal && exception is IOException or UnauthorizedAccessException)
            {
                File.Move(damaged + "-wal", database + "-wal");
                throw;
            }

            LogDamagedKept(database, damaged);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogNotDeleted(exception, database);
        }

        return false;
    }

    private void DeleteReplaced(string database)
    {
        try
        {
            // The database goes first: its WAL is part of it until then.
            File.Delete(database);
            foreach (var suffix in SideFiles)
            {
                File.Delete(database + suffix);
            }

            LogExpiredDeleted(database);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogNotDeleted(exception, database);
        }
    }
}
