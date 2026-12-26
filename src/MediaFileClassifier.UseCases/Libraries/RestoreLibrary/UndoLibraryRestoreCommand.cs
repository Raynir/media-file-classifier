using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

/// <summary>
/// Undoes the last restore of the open library: the data it replaced goes back, and what replaced it is kept for
/// <see cref="LibraryRestorer.UndoPeriod"/> in turn.
/// </summary>
/// <param name="RestoreId">The restore the user chose to undo, from <see cref="LibraryRestore.Id"/>, so a newer one isn't undone in its place.</param>
/// <param name="Progress">Receives the steps, on a background thread, or <c>null</c>.</param>
public sealed record UndoLibraryRestoreCommand(string RestoreId, IProgress<RestoreLibraryProgress>? Progress = null) : IRequest<RestoreFromBackupResult>;

/// <summary>
/// Gets the last restore of the open library while it can be undone, for Settings.
/// </summary>
public sealed record GetLibraryRestoreQuery : IRequest<LibraryRestore?>;

/// <summary>
/// A restore that can be undone.
/// </summary>
/// <param name="Id">Names it for <see cref="UndoLibraryRestoreCommand"/>.</param>
/// <param name="BackupCreatedAt">When the restored backup was made ("Restored to …").</param>
/// <param name="RestoredAt">When it was restored.</param>
/// <param name="UndoExpiresAt">From when it can't be undone.</param>
public sealed record LibraryRestore(string Id, DateTimeOffset BackupCreatedAt, DateTimeOffset RestoredAt, DateTimeOffset UndoExpiresAt);

/// <summary>
/// Handles <see cref="UndoLibraryRestoreCommand"/> and <see cref="GetLibraryRestoreQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="restorer">Closes and opens the library.</param>
/// <param name="files">Lists and moves the kept data.</param>
/// <param name="sender">Opens the library.</param>
/// <param name="clock">Clock.</param>
public sealed class UndoLibraryRestoreHandlers(
    ILibrarySession session,
    LibraryRestorer restorer,
    ILibraryRestoreFiles files,
    ISender sender,
    TimeProvider clock)
    : IRequestHandler<UndoLibraryRestoreCommand, RestoreFromBackupResult>,
        IRequestHandler<GetLibraryRestoreQuery, LibraryRestore?>
{
    /// <inheritdoc />
    public Task<RestoreFromBackupResult> Handle(UndoLibraryRestoreCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return restorer.RunExclusiveAsync(
            async library => FindLast(library.Layout) is { } kept && kept.Id.Equals(request.RestoreId, StringComparison.OrdinalIgnoreCase)
                ? await restorer.ReplaceAsync(library, () => files.UndoAsync(library.Layout, kept), kept, sender, request.Progress).ConfigureAwait(false)
                : new(RestoreFromBackupFailure.UndoExpired),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<LibraryRestore?> Handle(GetLibraryRestoreQuery request, CancellationToken cancellationToken) => Task.Run(
        () => session.Current is { } library && FindLast(library.Layout) is { RestoredBackupAt: { } backupAt } kept
            ? new LibraryRestore(kept.Id, backupAt, kept.KeptAt, kept.KeptAt + LibraryRestorer.UndoPeriod)
            : null,
        cancellationToken);

    // Data that an undo replaced isn't a restore's: with it left out, the restore before the undone one is the last.
    private KeptLibraryData? FindLast(LibraryLayout library) =>
        files.GetKept(library).FirstOrDefault(kept => kept.RestoredBackupAt is not null) is { } last && clock.GetUtcNow() < last.KeptAt + LibraryRestorer.UndoPeriod
            ? last
            : null;
}
