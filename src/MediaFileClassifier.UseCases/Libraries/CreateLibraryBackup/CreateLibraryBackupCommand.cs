using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.CreateLibraryBackup;

/// <summary>
/// Makes a backup of the open library's database now (MFC-1187): a compacted, self-contained copy (<c>VACUUM INTO</c>, D073)
/// in the library's <c>backups/</c> folder, named like the backups taken before a migration, so it shows in the list of
/// backups. Reads and writes carry on meanwhile; the copy holds the state of the moment it started. The metadata import
/// makes one before it merges (D931), and the library backup feature (E02-S09) reuses it. Restore it with
/// <see cref="RestoreLibrary.RestoreLibraryFromBackupCommand"/>.
/// </summary>
public sealed record CreateLibraryBackupCommand : IRequest<CreateLibraryBackupResult>
{
    /// <summary>
    /// Gets the library to back up, for a job, whose library may be closing; <see langword="null"/> for the open one.
    /// </summary>
    public IOpenLibrary? Library { get; init; }

    /// <summary>
    /// Gets a job type whose unfinished jobs the backup leaves out, or <c>null</c>. A backup a job makes of its own
    /// library holds that job as running, and restoring it would queue the job again.
    /// </summary>
    public string? LeaveOutUnfinishedJobs { get; init; }
}

/// <summary>
/// Why a backup wasn't made.
/// </summary>
public enum CreateLibraryBackupFailure
{
    /// <summary>
    /// No library is open.
    /// </summary>
    NoLibrary,

    /// <summary>
    /// The backup couldn't be written for another reason, which the log has. Nothing is left behind.
    /// </summary>
    NotWritten,

    /// <summary>
    /// The drive is full. Nothing is left behind.
    /// </summary>
    NoSpace,

    /// <summary>
    /// The backups folder or its drive can't be written to. Nothing is left behind.
    /// </summary>
    NotWritable,
}

/// <summary>
/// The result of <see cref="CreateLibraryBackupCommand"/>.
/// </summary>
/// <param name="Backup">The backup that was made, or <see langword="null"/> when it wasn't.</param>
/// <param name="Failure">Why it wasn't made, or <see langword="null"/> when it was.</param>
public sealed record CreateLibraryBackupResult(LibraryBackup? Backup, CreateLibraryBackupFailure? Failure = null)
{
    /// <summary>
    /// Gets a value indicating whether the backup was made.
    /// </summary>
    public bool Succeeded => Backup is not null;
}

/// <summary>
/// Handles <see cref="CreateLibraryBackupCommand"/>. The copy is written under a temporary name and renamed when it is
/// whole, so a backup that is listed is always complete. Cancelling stops the copy, removes the partial file and throws.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="store">Makes the path of the backup.</param>
/// <param name="logger">Logger.</param>
public sealed class CreateLibraryBackupCommandHandler(
    ILibrarySession session,
    ILibraryStore store,
    ILogger<CreateLibraryBackupCommandHandler> logger) : IRequestHandler<CreateLibraryBackupCommand, CreateLibraryBackupResult>
{
    private const string PartialSuffix = ".partial";

    /// <inheritdoc />
    public async Task<CreateLibraryBackupResult> Handle(CreateLibraryBackupCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if ((request.Library ?? session.Current) is not { } library)
        {
            return new CreateLibraryBackupResult(null, CreateLibraryBackupFailure.NoLibrary);
        }

        var directory = library.Layout.RootDirectory;
        string? partial = null;
        try
        {
            var backup = store.CreateBackupPath(directory, Library.CurrentSchemaVersion);
            partial = backup.Path + PartialSuffix;
            await library.Maintenance.BackupAsync(partial, cancellationToken).ConfigureAwait(false);
            if (request.LeaveOutUnfinishedJobs is { } jobType)
            {
                // Before the rename, so a backup never exists with the job in it.
                await store.RemoveUnfinishedJobsAsync(partial, jobType, cancellationToken).ConfigureAwait(false);
            }

            File.Move(partial, backup.Path);
            logger.LogInformation("Made a backup of {Library} in {BackupPath}", directory, backup.Path);
            return new CreateLibraryBackupResult(backup);
        }
        catch (OperationCanceledException)
        {
            DeletePartial(partial);
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DeletePartial(partial);
            cancellationToken.ThrowIfCancellationRequested();

            // SQLite's own errors (a full disk) are not IO exceptions, and only the store can name them.
            logger.LogError(ex, "Couldn't make a backup of {Library}", directory);
            var failure = store.GetWriteProblem(ex) switch
            {
                LibraryWriteProblem.NoSpace => CreateLibraryBackupFailure.NoSpace,
                LibraryWriteProblem.NotWritable => CreateLibraryBackupFailure.NotWritable,
                _ => CreateLibraryBackupFailure.NotWritten,
            };
            return new CreateLibraryBackupResult(null, failure);
        }
    }

    private void DeletePartial(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Couldn't remove the unfinished backup {BackupPath}", path);
        }
    }
}
