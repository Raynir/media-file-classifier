using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

/// <summary>
/// Restores the open library from a backup of it (MFC-365): a <c>.mfcbackup</c> file, one of the app's own <c>.db</c>
/// copies, or data an earlier restore replaced. The backup is unpacked and checked while the library is open; cancelling
/// that changes nothing. Then the library is closed, its data replaced, and the library opened again, which updates an
/// older backup. The replaced data is kept for <see cref="LibraryRestorer.UndoPeriod"/> (D1016).
/// </summary>
/// <param name="BackupPath">Full path of the backup.</param>
/// <param name="Progress">Receives the steps, on a background thread, or <c>null</c>.</param>
public sealed record RestoreLibraryFromBackupCommand(string BackupPath, IProgress<RestoreLibraryProgress>? Progress = null)
    : IRequest<RestoreFromBackupResult>;

/// <summary>
/// How far a restore is.
/// </summary>
/// <param name="Stage">The step.</param>
/// <param name="Fraction">The part of the step done, 0 to 1, or <c>null</c> when it isn't known.</param>
public sealed record RestoreLibraryProgress(RestoreLibraryStage Stage, double? Fraction);

/// <summary>
/// A step of a restore, in order. Only the first can be cancelled, and an undo doesn't have it.
/// </summary>
public enum RestoreLibraryStage
{
    /// <summary>
    /// Unpacking and checking the backup. The library is still open.
    /// </summary>
    Unpacking,

    /// <summary>
    /// Closing the library.
    /// </summary>
    Closing,

    /// <summary>
    /// Replacing the data.
    /// </summary>
    Replacing,

    /// <summary>
    /// Opening the library, and updating an older one.
    /// </summary>
    Opening,
}

/// <summary>
/// Why a library wasn't restored. Except for <see cref="NotPutBack"/>, it's open and unchanged.
/// </summary>
public enum RestoreFromBackupFailure
{
    /// <summary>
    /// Another reason, which the log has.
    /// </summary>
    Other,

    /// <summary>
    /// No library is open, or another one was opened meanwhile.
    /// </summary>
    NoLibrary,

    /// <summary>
    /// Another restore, or resolving the matches of a metadata import, is running.
    /// </summary>
    Busy,

    /// <summary>
    /// A metadata import is unfinished.
    /// </summary>
    ImportRunning,

    /// <summary>
    /// The backup file is gone.
    /// </summary>
    BackupMissing,

    /// <summary>
    /// The backup file can't be read.
    /// </summary>
    BackupNotReadable,

    /// <summary>
    /// The backup is damaged.
    /// </summary>
    BackupDamaged,

    /// <summary>
    /// The file isn't a library backup.
    /// </summary>
    NotABackup,

    /// <summary>
    /// The file is a metadata package.
    /// </summary>
    MetadataPackage,

    /// <summary>
    /// A newer version of the app made the backup.
    /// </summary>
    NewerVersion,

    /// <summary>
    /// It's a backup of <see cref="RestoreFromBackupResult.OtherLibraryName"/> (D1015).
    /// </summary>
    OtherLibrary,

    /// <summary>
    /// The library's drive has too little room, by <see cref="RestoreFromBackupResult.MissingBytes"/> when that is known.
    /// </summary>
    NoSpace,

    /// <summary>
    /// The library's drive is formatted with FAT32, which can't hold a database of 4 GB or more.
    /// </summary>
    FileTooLarge,

    /// <summary>
    /// The library's folder can't be written.
    /// </summary>
    NotWritable,

    /// <summary>
    /// The restore can't be undone: more than <see cref="LibraryRestorer.UndoPeriod"/> has passed, its data is gone, or
    /// a newer restore followed.
    /// </summary>
    UndoExpired,

    /// <summary>
    /// The files couldn't be replaced, e.g. because another program uses them.
    /// </summary>
    NotReplaced,

    /// <summary>
    /// The library didn't open with the restored data, so the old data was put back.
    /// </summary>
    OpenFailed,

    /// <summary>
    /// The library couldn't be opened again. No library is open, and its data is at
    /// <see cref="RestoreFromBackupResult.DataPath"/>.
    /// </summary>
    NotPutBack,
}

/// <summary>
/// The result of <see cref="RestoreLibraryFromBackupCommand"/> and <see cref="UndoLibraryRestoreCommand"/>.
/// </summary>
/// <param name="Failure">Why it wasn't restored, or <c>null</c> when it was.</param>
public sealed record RestoreFromBackupResult(RestoreFromBackupFailure? Failure)
{
    /// <summary>
    /// Gets a value indicating whether the library was restored.
    /// </summary>
    public bool Succeeded => Failure is null;

    /// <summary>
    /// Gets a value indicating whether the library was restored but isn't open, because another one was opened meanwhile
    /// and stays open.
    /// </summary>
    public bool OtherIsOpen { get; init; }

    /// <summary>
    /// Gets the data that was replaced. After a restore, its ID is what <see cref="UndoLibraryRestoreCommand"/> takes, and
    /// it says when the restored backup was made.
    /// </summary>
    public KeptLibraryData? Kept { get; init; }

    /// <summary>
    /// Gets the name of the library that a backup of another library is of.
    /// </summary>
    public string? OtherLibraryName { get; init; }

    /// <summary>
    /// Gets how much more room is needed.
    /// </summary>
    public long? MissingBytes { get; init; }

    /// <summary>
    /// Gets where the library's database is, when the library couldn't be opened again.
    /// </summary>
    public string? DataPath { get; init; }
}

/// <summary>
/// Handles <see cref="RestoreLibraryFromBackupCommand"/>.
/// </summary>
/// <param name="restorer">Closes and opens the library.</param>
/// <param name="files">Unpacks the backup and moves the files.</param>
/// <param name="sender">Opens the library.</param>
/// <param name="logger">Logger.</param>
public sealed class RestoreLibraryFromBackupCommandHandler(
    LibraryRestorer restorer,
    ILibraryRestoreFiles files,
    ISender sender,
    ILogger<RestoreLibraryFromBackupCommandHandler> logger) : IRequestHandler<RestoreLibraryFromBackupCommand, RestoreFromBackupResult>
{
    /// <inheritdoc />
    public Task<RestoreFromBackupResult> Handle(RestoreLibraryFromBackupCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return restorer.RunExclusiveAsync(
            async library =>
            {
                PreparedRestore prepared;
                try
                {
                    var progress = request.Progress;
                    progress?.Report(new RestoreLibraryProgress(RestoreLibraryStage.Unpacking, 0));
                    prepared = await files.PrepareAsync(
                        request.BackupPath,
                        library.Layout,
                        library.Library.Id,
                        LibraryRestorer.LeftOutJobs,
                        progress is null ? null : new UnpackingProgress(progress),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (LibraryRestoreException exception)
                {
                    logger.LogError(exception, "Couldn't restore {Library} from {BackupPath}: {Problem}", library.Layout.RootDirectory, request.BackupPath, exception.Problem);
                    return new(ToFailure(exception.Problem)) { MissingBytes = exception.MissingBytes, OtherLibraryName = exception.LibraryName };
                }

                try
                {
                    // The last moment to cancel.
                    cancellationToken.ThrowIfCancellationRequested();
                    return await restorer.ReplaceAsync(library, () => files.ReplaceAsync(prepared), returnTo: null, sender, request.Progress).ConfigureAwait(false);
                }
                finally
                {
                    await files.DiscardAsync(prepared).ConfigureAwait(false);
                }
            },
            cancellationToken);
    }

    /// <summary>
    /// Maps why a backup couldn't be made ready.
    /// </summary>
    /// <param name="problem">The problem.</param>
    /// <returns>The failure.</returns>
    internal static RestoreFromBackupFailure ToFailure(LibraryRestoreProblem problem) => problem switch
    {
        LibraryRestoreProblem.Missing => RestoreFromBackupFailure.BackupMissing,
        LibraryRestoreProblem.NotReadable => RestoreFromBackupFailure.BackupNotReadable,
        LibraryRestoreProblem.NotABackup => RestoreFromBackupFailure.NotABackup,
        LibraryRestoreProblem.MetadataPackage => RestoreFromBackupFailure.MetadataPackage,
        LibraryRestoreProblem.Damaged => RestoreFromBackupFailure.BackupDamaged,
        LibraryRestoreProblem.NewerVersion => RestoreFromBackupFailure.NewerVersion,
        LibraryRestoreProblem.OtherLibrary => RestoreFromBackupFailure.OtherLibrary,
        LibraryRestoreProblem.NoSpace => RestoreFromBackupFailure.NoSpace,
        LibraryRestoreProblem.FileTooLarge => RestoreFromBackupFailure.FileTooLarge,
        LibraryRestoreProblem.NotWritable => RestoreFromBackupFailure.NotWritable,
        _ => RestoreFromBackupFailure.Other,
    };
}

/// <summary>
/// Passes the unpacked part on as progress of the first step.
/// </summary>
/// <param name="progress">Receives it.</param>
internal sealed class UnpackingProgress(IProgress<RestoreLibraryProgress> progress) : IProgress<double>
{
    /// <inheritdoc />
    public void Report(double value) => progress.Report(new RestoreLibraryProgress(RestoreLibraryStage.Unpacking, value));
}
