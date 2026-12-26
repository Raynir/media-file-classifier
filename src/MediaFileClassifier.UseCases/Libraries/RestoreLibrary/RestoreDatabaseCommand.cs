using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Maintenance.CheckIntegrity;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

/// <summary>
/// Restores one of the app's own database copies over the open library's database, after a failed integrity check
/// (E02-S06-T03) or to undo a metadata import (D931): checks the copy, closes the library, keeps the replaced database in
/// the backups folder, puts the copy in its place, opens the library again (which migrates it) and checks it. Once the
/// library is closed it isn't cancelled, so the library is never left closed half-way. A backup the user picks goes
/// through <see cref="RestoreLibraryFromBackupCommand"/>.
/// </summary>
/// <param name="BackupPath">Full path of the copy.</param>
/// <param name="IsDamaged">
/// Whether the present database is damaged, and kept for good (D449). Otherwise it's deleted after 14 days (D979).
/// </param>
public sealed record RestoreDatabaseCommand(string BackupPath, bool IsDamaged) : IRequest<RestoreLibraryResult>
{
    /// <summary>
    /// Gets a value indicating whether the caller has paused the clean-up already (<see cref="KeptLibraryCleanup"/>).
    /// </summary>
    internal bool IsCleanupPaused { get; init; }
}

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
    /// The backup can't be read now, e.g. because another program uses it. It may be sound. Nothing was changed.
    /// </summary>
    BackupNotReadable,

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
/// The result of <see cref="RestoreDatabaseCommand"/>.
/// </summary>
/// <param name="Failure">Why it wasn't restored, or <c>null</c> when it was.</param>
/// <param name="Report">After a restore, the integrity check of the restored library, or <c>null</c> when it couldn't run.</param>
/// <param name="DamagedPath">Where the damaged database is kept, once it was moved.</param>
public sealed record RestoreLibraryResult(RestoreLibraryFailure? Failure, IntegrityReport? Report = null, string? DamagedPath = null)
{
    /// <summary>
    /// Gets a value indicating whether the backup was restored.
    /// </summary>
    public bool Succeeded => Failure is null;
}

/// <summary>
/// Handles <see cref="RestoreDatabaseCommand"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="switcher">Closes the open library.</param>
/// <param name="store">Checks the backup and swaps the database files.</param>
/// <param name="sender">Opens the library again and checks it.</param>
/// <param name="logger">Logger.</param>
/// <param name="cleanup">Paused meanwhile, or <c>null</c> when there is none.</param>
public sealed class RestoreDatabaseCommandHandler(
    ILibrarySession session,
    LibrarySwitcher switcher,
    ILibraryStore store,
    ISender sender,
    ILogger<RestoreDatabaseCommandHandler> logger,
    KeptLibraryCleanup? cleanup = null) : IRequestHandler<RestoreDatabaseCommand, RestoreLibraryResult>
{
    /// <inheritdoc />
    public async Task<RestoreLibraryResult> Handle(RestoreDatabaseCommand request, CancellationToken cancellationToken)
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
        if (check.CouldNotRun)
        {
            logger.LogError("The backup {BackupPath} of {Library} can't be read: {Problems}", backup, directory, string.Join(" | ", check.Problems));
            return new RestoreLibraryResult(RestoreLibraryFailure.BackupNotReadable);
        }

        if (!check.IsOk)
        {
            logger.LogError(
                "The backup {BackupPath} of {Library} is damaged too: {Problems}",
                backup,
                directory,
                string.Join(" | ", check.Problems.Take(CheckLibraryIntegrityQueryHandler.LoggedProblems)));
            return new RestoreLibraryResult(RestoreLibraryFailure.BackupDamaged);
        }

        RestoreLibraryResult replaced;

        // Its clean-up would take the copy that is put in place for a leftover. It needn't wait for the check below, which
        // takes long on a large library.
        using (cleanup is null || request.IsCleanupPaused ? null : await cleanup.PauseAsync(cancellationToken).ConfigureAwait(false))
        {
            // Another library the user opens meanwhile would be closed again, so a switch waits. Taken after the clean-up
            // is paused, because the other order can deadlock.
            replaced = await switcher.RunUninterruptedAsync(
                async () => ReferenceEquals(session.Current, library)
                    ? await ReplaceAsync(library, backup, request.IsDamaged).ConfigureAwait(false)

                    // Another library was opened, or this one was closed or restored, while the backup was checked.
                    : new RestoreLibraryResult(RestoreLibraryFailure.NoLibrary),
                cancellationToken).ConfigureAwait(false);
        }

        if (replaced.Failure is not null)
        {
            return replaced;
        }

        return replaced with { Report = await CheckAsync(library.Layout.RootDirectory).ConfigureAwait(false) };
    }

    // The database is replaced whether the check runs or not, and the caller must hear where the old one is.
    private async Task<IntegrityReport?> CheckAsync(string directory)
    {
        try
        {
            var report = await sender.Send(new CheckLibraryIntegrityQuery(), CancellationToken.None).ConfigureAwait(false);
            if (session.Current is { } library && RecentLibraries.SamePath(library.Layout.RootDirectory, directory))
            {
                return report;
            }

            // It may be the check of the library that was opened meanwhile.
            logger.LogWarning("{Library} was closed before its check after a restore ended", directory);
        }
#pragma warning disable CA1031 // E.g. the library was closed during the check.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            logger.LogError(exception, "Couldn't check {Library} after its database was replaced", directory);
        }

        return null;
    }

    private async Task<RestoreLibraryResult> ReplaceAsync(IOpenLibrary library, string backup, bool isDamaged)
    {
        var directory = library.Layout.RootDirectory;

        // From here on the library is closed, so the steps run to the end whatever the token says.
        await switcher.CloseAsync(library).ConfigureAwait(false);
        string damagedPath;
        try
        {
            damagedPath = await store.ReplaceDatabaseAsync(directory, backup, isDamaged, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is LibraryOpenException or IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Couldn't put the backup {BackupPath} in place in {Library}", backup, directory);
            await ReopenAsync(directory).ConfigureAwait(false);
            return new RestoreLibraryResult(RestoreLibraryFailure.NotReplaced);
        }

        var copies = new UpdateCopies(store, directory, logger);
        var opened = await OpenAsync(directory).ConfigureAwait(false);
        if (!opened.Succeeded)
        {
            logger.LogError("The library {Library} didn't open after restoring {BackupPath}: {Error}", directory, backup, opened.Error);
            try
            {
                await store.PutBackDatabaseAsync(directory, damagedPath, CancellationToken.None).ConfigureAwait(false);
                copies.DeleteNew();
            }
            catch (Exception ex) when (ex is LibraryOpenException or IOException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Couldn't put the damaged database {DamagedPath} back into {Library}", damagedPath, directory);

                // When it stopped halfway, the old database can be in the library folder already.
                var old = ex is FileNotFoundException || File.Exists(damagedPath) ? damagedPath : library.Layout.DatabasePath;
                return new RestoreLibraryResult(RestoreLibraryFailure.NotPutBack, DamagedPath: old);
            }

            await ReopenAsync(directory).ConfigureAwait(false);
            return new RestoreLibraryResult(RestoreLibraryFailure.OpenFailed);
        }

        return new RestoreLibraryResult(Failure: null, DamagedPath: damagedPath);
    }

    // Whatever stops it from opening, the replaced database has to go back.
    private async Task<OpenLibraryResult> OpenAsync(string directory)
    {
        try
        {
            return await sender.Send(new OpenLibraryCommand(directory), CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // E.g. SQLite's own errors on a damaged database or a full disk.
        catch (Exception ex) when (ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            logger.LogError(ex, "The library {Library} didn't open after its database was replaced", directory);
            return new OpenLibraryResult(directory, LibraryOpenError.NotWritable);
        }
    }

    private async Task ReopenAsync(string directory)
    {
        var reopened = await OpenAsync(directory).ConfigureAwait(false);
        if (!reopened.Succeeded)
        {
            logger.LogError("Couldn't open the library {Library} again after a failed restore: {Error}", directory, reopened.Error);
        }
    }
}
