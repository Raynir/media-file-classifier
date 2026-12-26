using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.LibraryPackages.ExpireImportBackups;

/// <summary>
/// Deletes the backup of the last metadata import once <see cref="PackageImport.UndoPeriod"/> has passed (D931), sent when
/// a library opens. It never fails; a file that can't be deleted is tried again at the next open. The databases that
/// undone imports replaced are <see cref="Libraries.RestoreLibrary.KeptLibraryCleanup"/>'s.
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
        }
#pragma warning disable CA1031 // Housekeeping: the library opens whatever happens here.
        catch (Exception exception) when (exception is not OutOfMemoryException and not OperationCanceledException)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "Couldn't remove the expired import backups of {Library}", library.Layout.RootDirectory);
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
