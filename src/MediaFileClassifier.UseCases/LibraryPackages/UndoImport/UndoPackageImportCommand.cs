using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.UseCases.Activity.RecordActivity;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.LibraryPackages.UndoImport;

/// <summary>
/// Undoes the last metadata import by restoring the backup made before it (MFC-494, D931). The library closes and opens
/// again. The database it replaced is kept in the backups folder for <see cref="PackageImport.UndoPeriod"/>.
/// </summary>
/// <param name="ImportId">The import the user chose to undo, so a newer one isn't undone in its place.</param>
public sealed record UndoPackageImportCommand(Guid ImportId) : IRequest<UndoPackageImportResult>;

/// <summary>
/// How an undo ended.
/// </summary>
public enum UndoImportOutcome
{
    /// <summary>The library is as it was before the import.</summary>
    Done,

    /// <summary>No library is open. Nothing was changed.</summary>
    Unavailable,

    /// <summary>An import is unfinished. Nothing was changed.</summary>
    ImportRunning,

    /// <summary>Matches of the report are being resolved, or an undo is running. Nothing was changed.</summary>
    Busy,

    /// <summary>The import isn't the report's, e.g. it was already undone. Nothing was changed.</summary>
    NoReport,

    /// <summary>The backup is gone, or <see cref="PackageImport.UndoPeriod"/> has passed. Nothing was changed.</summary>
    Expired,

    /// <summary>The backup failed its integrity check. Nothing was changed.</summary>
    BackupDamaged,

    /// <summary>The backup couldn't be put in place. The library is as before the undo.</summary>
    NotReplaced,

    /// <summary>The restored library didn't open. The previous library was put back.</summary>
    OpenFailed,

    /// <summary>The previous library couldn't be put back; it is at <see cref="UndoPackageImportResult.DatabasePath"/>.</summary>
    NotPutBack,
}

/// <summary>
/// The result of <see cref="UndoPackageImportCommand"/>.
/// </summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="DatabasePath">
/// Where the replaced database is kept, after <see cref="UndoImportOutcome.Done"/> and
/// <see cref="UndoImportOutcome.NotPutBack"/>.
/// </param>
public sealed record UndoPackageImportResult(UndoImportOutcome Outcome, string? DatabasePath = null);

/// <summary>
/// Handles <see cref="UndoPackageImportCommand"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="switcher">Makes a library switch wait for the undo, which closes and opens the library.</param>
/// <param name="sender">Restores the backup.</param>
/// <param name="imports">The state of the imports.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
/// <param name="cleanup">Paused meanwhile, or <c>null</c> when there is none.</param>
/// <param name="work">Where the undo registers for quitting to wait, or <see langword="null"/> for none.</param>
public sealed class UndoPackageImportCommandHandler(
    ILibrarySession session,
    LibrarySwitcher switcher,
    ISender sender,
    PackageImports imports,
    TimeProvider clock,
    ILogger<UndoPackageImportCommandHandler> logger,
    KeptLibraryCleanup? cleanup = null,
    LibraryWorkRegistry? work = null) : IRequestHandler<UndoPackageImportCommand, UndoPackageImportResult>
{
    /// <inheritdoc />
    public async Task<UndoPackageImportResult> Handle(UndoPackageImportCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Held to the end: an import that starts now is refused, and so is resolving.
        if (!await PackageResolveLock.Gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return new(UndoImportOutcome.Busy);
        }

        try
        {
            // Quitting waits for it from here (MFC-1214). One asked for while the app closes doesn't start.
            using var running = work?.TryBeginReopeningUndo();
            if (work is not null && running is null)
            {
                return new(UndoImportOutcome.Busy);
            }

            // The clean-up first, as in every restore: in the other order, the two could wait for each other for good.
            using var paused = cleanup is null ? null : await cleanup.PauseAsync(cancellationToken).ConfigureAwait(false);

            // Another library opened meanwhile would be closed again, or get the last steps of this one (D1094).
            return await switcher.RunUninterruptedAsync(() => UndoAsync(request.ImportId, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            PackageResolveLock.Gate.Release();
        }
    }

    private async Task<UndoPackageImportResult> UndoAsync(Guid importId, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library)
        {
            return new(UndoImportOutcome.Unavailable);
        }

        var unfinished = await library.Jobs.GetUnfinishedJobsAsync(cancellationToken).ConfigureAwait(false);
        if (unfinished.Any(job => job.Type == PackageImportJobs.Job))
        {
            return new(UndoImportOutcome.ImportRunning);
        }

        var import = (await library.ImportReport.GetAsync(cancellationToken).ConfigureAwait(false))?.Import;
        if (import is null || import.Id != importId)
        {
            return new(UndoImportOutcome.NoReport);
        }

        var layout = library.Layout;
        var backup = import.BackupFileName is { } name ? ImportBackups.PathOf(layout, name) : null;
        if (backup is null || !File.Exists(backup) || clock.GetUtcNow() >= import.UndoExpiresAt)
        {
            return new(UndoImportOutcome.Expired);
        }

        // From the restore on, this backup has served: the record has the next import delete it if this run can't.
        new PendingImportBackups(layout, logger).Add(backup);
        var restored = await sender.Send(new RestoreDatabaseCommand(backup, IsDamaged: false) { IsCleanupPaused = cleanup is not null }, cancellationToken).ConfigureAwait(false);
        if (restored.Failure is { } failure)
        {
            return failure switch
            {
                RestoreLibraryFailure.BackupDamaged => new(UndoImportOutcome.BackupDamaged),
                RestoreLibraryFailure.BackupMissing => new(UndoImportOutcome.Expired),
                RestoreLibraryFailure.NotReplaced or RestoreLibraryFailure.BackupNotReadable => new(UndoImportOutcome.NotReplaced),
                RestoreLibraryFailure.OpenFailed => new(UndoImportOutcome.OpenFailed),
                RestoreLibraryFailure.NotPutBack => new(UndoImportOutcome.NotPutBack, restored.DamagedPath),
                _ => new(UndoImportOutcome.Unavailable),
            };
        }

        logger.LogInformation("Undid a metadata import into {Library}", layout.RootDirectory);
        await ForgetUndoneImportAsync(layout, backup).ConfigureAwait(false);

        // Into the restored library, which has no row of the import: the backup is older than it.
        var counts = new Dictionary<string, long>
        {
            [ActivityCounts.Undone] = 1,
            [ActivityCounts.MetadataImport] = import.FinishedAt.ToUnixTimeMilliseconds(),
        };
        await sender.Send(new RecordActivityCommand(ActivityEventType.LibraryImport, Counts: counts), CancellationToken.None).ConfigureAwait(false);
        return new(UndoImportOutcome.Done, restored.DamagedPath);
    }

    // The library is restored; what follows only clears files and the report's claim to an undo, so it isn't cancelled.
    private async Task ForgetUndoneImportAsync(LibraryLayout layout, string backup)
    {
        // The copy is the undone import's: the report the backup brought back has none.
        TryDelete(layout.ImportedPackagePath);
        TryDelete(layout.PartialImportedPackagePath);
        if (TryDelete(backup))
        {
            new PendingImportBackups(layout, logger).Remove(backup);
        }

        imports.Forget();
        if (session.Current is not { } library)
        {
            return;
        }

        try
        {
            // The report of an earlier import came back with the backup, naming a backup that is gone (D931).
            var previous = (await library.ImportReport.GetAsync(CancellationToken.None).ConfigureAwait(false))?.Import.BackupFileName;
            if (previous is not null)
            {
                if (ImportBackups.PathOf(layout, previous) is { } path)
                {
                    TryDelete(path);
                }

                await library.ImportReport.ForgetBackupAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // The undo is done; the next open tidies up again.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "Couldn't end the undo of an earlier import in {Library}", layout.RootDirectory);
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
