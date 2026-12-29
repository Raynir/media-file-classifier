using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.BackUpLibrary;

/// <summary>
/// Handles <see cref="BackUpLibraryCommand"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="files">Writes the backup.</param>
/// <param name="work">Told about the backup, which ends when the library closes.</param>
/// <param name="pruner">Deletes older automatic backups.</param>
/// <param name="backups">The libraries being backed up.</param>
/// <param name="logger">Logger.</param>
public sealed partial class BackUpLibraryCommandHandler(
    ILibrarySession session,
    ILibraryBackupFiles files,
    LibraryWorkRegistry work,
    AutomaticBackupPruner pruner,
    RunningBackups backups,
    ILogger<BackUpLibraryCommandHandler> logger) : IRequestHandler<BackUpLibraryCommand, BackUpLibraryResult>
{
    /// <summary>
    /// Jobs a restore mustn't start again (D981): both need a file or a request that is gone by then.
    /// </summary>
    private static readonly string[] LeftOutJobs = [PackageImportJobs.Job, PackageExportJobs.Job];

    /// <inheritdoc />
    public async Task<BackUpLibraryResult> Handle(BackUpLibraryCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Folder);

        if (session.Current is not { } library)
        {
            return new BackUpLibraryResult(null, BackUpLibraryFailure.NoLibrary);
        }

        if (!backups.TryStart(library.Library.Id))
        {
            return new BackUpLibraryResult(null, BackUpLibraryFailure.AlreadyRunning);
        }

        using var running = work.Begin(library, LibraryWorkKind.Backup, cancellationToken);
        try
        {
            var options = new LibraryBackupOptions(request.Folder, request.IncludeThumbnails, request.IsAutomatic, LeftOutJobs);
            var backup = await files.WriteAsync(library, options, request.Progress, running.Token).ConfigureAwait(false);
            if (request is { IsAutomatic: true, KeepLast: { } keepLast })
            {
                await PruneAsync(backup, keepLast, running.Token).ConfigureAwait(false);
            }

            return new BackUpLibraryResult(backup);
        }
        catch (LibraryBackupException exception)
        {
            var failure = exception.Problem switch
            {
                LibraryBackupProblem.FolderNotFound => BackUpLibraryFailure.FolderNotFound,
                LibraryBackupProblem.NotWritable => BackUpLibraryFailure.NotWritable,
                LibraryBackupProblem.NoSpace => BackUpLibraryFailure.NoSpace,
                LibraryBackupProblem.CheckFailed => BackUpLibraryFailure.CheckFailed,
                _ => BackUpLibraryFailure.Other,
            };
            return new BackUpLibraryResult(null, failure, exception.MissingBytes);
        }
        finally
        {
            backups.End(library.Library.Id);
        }
    }

    // The backup is made: whatever stops this, even a cancel, only leaves older files for the next time.
    private async Task PruneAsync(LibraryBackupFile backup, int keepLast, CancellationToken cancellationToken)
    {
        try
        {
            var deleted = await pruner.PruneAsync(backup, keepLast, cancellationToken).ConfigureAwait(false);
            if (deleted > 0)
            {
                LogPruned(deleted);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogPruneFailed(exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} older automatic backups")]
    private partial void LogPruned(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete the older automatic backups")]
    private partial void LogPruneFailed(Exception exception);
}
