using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.LibraryPackages.ExpireImportBackups;

/// <summary>
/// Deletes what Undo of a metadata import no longer needs in the open library, sent when a library opens: the import's
/// backup once <see cref="PackageImport.UndoPeriod"/> has passed (D931), and the databases that undone imports replaced
/// longer ago than that. It never fails; a file that can't be deleted is tried again at the next open.
/// </summary>
public sealed record ExpireImportBackupsCommand : IRequest;

/// <summary>
/// Handles <see cref="ExpireImportBackupsCommand"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class ExpireImportBackupsCommandHandler(
    ILibrarySession session,
    TimeProvider clock,
    ILogger<ExpireImportBackupsCommandHandler> logger) : IRequestHandler<ExpireImportBackupsCommand>
{
    /// <inheritdoc />
    public async Task Handle(ExpireImportBackupsCommand request, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library)
        {
            return;
        }

        var now = clock.GetUtcNow();
        try
        {
            var import = (await library.ImportReport.GetAsync(cancellationToken).ConfigureAwait(false))?.Import;
            if (import?.BackupFileName is { } name)
            {
                var path = ImportBackups.PathOf(library.Layout, name);
                if ((path is null || !File.Exists(path) || now >= import.UndoExpiresAt) && (path is null || TryDelete(path)))
                {
                    await library.ImportReport.ForgetBackupAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            DeleteOldReplacedDatabases(library.Layout, now);
        }
#pragma warning disable CA1031 // Housekeeping: the library opens whatever happens here.
        catch (Exception exception) when (exception is not OutOfMemoryException and not OperationCanceledException)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "Couldn't remove the expired import backups of {Library}", library.Layout.RootDirectory);
        }
    }

    private void DeleteOldReplacedDatabases(LibraryLayout layout, DateTimeOffset now)
    {
        if (!Directory.Exists(layout.BackupsDirectory))
        {
            return;
        }

        // With the sidecar files, so one that couldn't be deleted after its database is found again.
        var names = Directory.GetFiles(layout.BackupsDirectory, "library-replaced-*")
            .Select(path => path.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) || path.EndsWith("-shm", StringComparison.OrdinalIgnoreCase) ? path[..^4] : path)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var path in names)
        {
            if (LibraryLayout.TryParseReplacedDatabaseName(Path.GetFileName(path), out var replacedAt)
                && now >= replacedAt + PackageImport.UndoPeriod
                && TryDelete(path))
            {
                // The database goes first: its WAL is part of it until then.
                TryDelete(path + "-wal");
                TryDelete(path + "-shm");
                logger.LogInformation("Deleted the database that an undone import replaced, {Path}", path);
            }
        }
    }

    // True when the file is gone.
    private bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Couldn't delete {Path}", path);
            return false;
        }
    }
}
