using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Maintenance.CheckIntegrity;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

/// <summary>
/// Restores a backup file over the open library's database (E02-S06-T03, MFC-1187): checks the backup, closes the library, keeps the damaged database in the backups folder, puts the
/// backup in its place, opens the library again (which migrates it) and checks it. Once the library is closed it
/// isn't cancelled, so the library is never left closed half-way.
/// </summary>
/// <param name="BackupPath">Full path of the backup: one of the library's backups, or any backup file of it. Used after a damaged
/// database, and to undo a metadata import (D931).</param>
public sealed record RestoreLibraryFromBackupCommand(string BackupPath) : IRequest<RestoreLibraryResult>;

/// <summary>
/// Why a backup wasn't restored.
/// </summary>
public enum RestoreLibraryFailure
{
    /// <summary>
    /// No library is open.
    /// </summary>
    NoLibrary,

    /// <summary>
    /// The backup failed its own integrity check. Nothing was changed.
    /// </summary>
    BackupDamaged,

    /// <summary>
    /// The backup file doesn't exist, e.g. it was removed. Nothing was changed.
    /// </summary>
    BackupMissing,

    /// <summary>
    /// The database files couldn't be moved. They were put back and the library opened again.
    /// </summary>
    NotReplaced,

    /// <summary>
    /// The restored library didn't open. The damaged database was put back and the library opened again.
    /// </summary>
    OpenFailed,

    /// <summary>
    /// The restored library didn't open, and the damaged database couldn't be put back either. It stays in the
    /// backups folder, at <see cref="RestoreLibraryResult.DamagedPath"/>.
    /// </summary>
    NotPutBack,
}

/// <summary>
/// The result of <see cref="RestoreLibraryFromBackupCommand"/>.
/// </summary>
/// <param name="Failure">Why it wasn't restored, or <c>null</c> when it was.</param>
/// <param name="Report">After a restore, the integrity check of the restored library.</param>
/// <param name="DamagedPath">Where the damaged database is kept, once it was moved.</param>
public sealed record RestoreLibraryResult(RestoreLibraryFailure? Failure, IntegrityReport? Report = null, string? DamagedPath = null)
{
    /// <summary>
    /// Gets a value indicating whether the backup was restored.
    /// </summary>
    public bool Succeeded => Failure is null;
}

/// <summary>
/// Handles <see cref="RestoreLibraryFromBackupCommand"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="switcher">Closes the open library.</param>
/// <param name="store">Checks the backup and swaps the database files.</param>
/// <param name="sender">Opens the library again and checks it.</param>
/// <param name="logger">Logger.</param>
public sealed class RestoreLibraryFromBackupCommandHandler(
    ILibrarySession session,
    LibrarySwitcher switcher,
    ILibraryStore store,
    ISender sender,
    ILogger<RestoreLibraryFromBackupCommandHandler> logger) : IRequestHandler<RestoreLibraryFromBackupCommand, RestoreLibraryResult>
{
    /// <inheritdoc />
    public async Task<RestoreLibraryResult> Handle(RestoreLibraryFromBackupCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library)
        {
            return new RestoreLibraryResult(RestoreLibraryFailure.NoLibrary);
        }

        var directory = library.Layout.RootDirectory;
        var backup = request.BackupPath;
        if (!File.Exists(backup))
        {
            logger.LogError("The backup {BackupPath} of {Library} doesn't exist", backup, directory);
            return new RestoreLibraryResult(RestoreLibraryFailure.BackupMissing);
        }

        var check = await store.CheckBackupAsync(backup, cancellationToken).ConfigureAwait(false);
        if (!check.IsOk)
        {
            logger.LogError(
                "The backup {BackupPath} of {Library} is damaged too: {Problems}",
                backup,
                directory,
                string.Join(" | ", check.Problems.Take(CheckLibraryIntegrityQueryHandler.LoggedProblems)));
            return new RestoreLibraryResult(RestoreLibraryFailure.BackupDamaged);
        }

        // From here on the library is closed, so the steps run to the end whatever the token says.
        await switcher.CloseAsync(library).ConfigureAwait(false);
        string damagedPath;
        try
        {
            damagedPath = await store.ReplaceDamagedDatabaseAsync(directory, backup, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is LibraryOpenException or IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Couldn't put the backup {BackupPath} in place in {Library}", backup, directory);
            await ReopenAsync(directory).ConfigureAwait(false);
            return new RestoreLibraryResult(RestoreLibraryFailure.NotReplaced);
        }

        var opened = await sender.Send(new OpenLibraryCommand(directory), CancellationToken.None).ConfigureAwait(false);
        if (!opened.Succeeded)
        {
            logger.LogError("The library {Library} didn't open after restoring {BackupPath}: {Error}", directory, backup, opened.Error);
            try
            {
                await store.PutBackDamagedDatabaseAsync(directory, damagedPath, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is LibraryOpenException or IOException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Couldn't put the damaged database {DamagedPath} back into {Library}", damagedPath, directory);
                return new RestoreLibraryResult(RestoreLibraryFailure.NotPutBack, DamagedPath: damagedPath);
            }

            await ReopenAsync(directory).ConfigureAwait(false);
            return new RestoreLibraryResult(RestoreLibraryFailure.OpenFailed);
        }

        var report = await sender.Send(new CheckLibraryIntegrityQuery(), CancellationToken.None).ConfigureAwait(false);
        return new RestoreLibraryResult(Failure: null, report, damagedPath);
    }

    private async Task ReopenAsync(string directory)
    {
        var reopened = await sender.Send(new OpenLibraryCommand(directory), CancellationToken.None).ConfigureAwait(false);
        if (!reopened.Succeeded)
        {
            logger.LogError("Couldn't open the library {Library} again after a failed restore: {Error}", directory, reopened.Error);
        }
    }
}
