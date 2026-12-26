using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

/// <summary>
/// Restores a backup as a new library and opens it (MFC-365). The library keeps the backup's ID, so nothing is restored
/// when the library is on this computer already. Cancelling or a failure removes what was written, and the library that
/// is open stays open. Only the unpacking can be cancelled.
/// </summary>
/// <param name="BackupPath">Full path of the backup, as for <see cref="RestoreLibraryFromBackupCommand"/>.</param>
/// <param name="ParentDirectory">The folder the library folder goes in, which is created.</param>
/// <param name="Name">The library's name.</param>
/// <param name="Progress">Receives the steps, unpacking and opening, on a background thread, or <c>null</c>.</param>
public sealed record RestoreLibraryAsNewCommand(
    string BackupPath,
    string ParentDirectory,
    string Name,
    IProgress<RestoreLibraryProgress>? Progress = null) : IRequest<RestoreLibraryAsNewResult>
{
    /// <summary>
    /// Gets a value indicating whether the backup is restored although its library is on this computer already. For a
    /// library that doesn't open, which is left as it is; the open library is never restored a second time.
    /// </summary>
    public bool AllowSecondCopy { get; init; }
}

/// <summary>
/// Why a backup wasn't restored as a new library.
/// </summary>
public enum RestoreLibraryAsNewFailure
{
    /// <summary>
    /// Another reason, which the log has.
    /// </summary>
    Other,

    /// <summary>
    /// The name or location can't be used: <see cref="RestoreLibraryAsNewResult.LocationError"/>.
    /// </summary>
    Location,

    /// <summary>
    /// The library is on this computer, in <see cref="RestoreLibraryAsNewResult.LibraryDirectory"/>.
    /// </summary>
    AlreadyOnThisComputer,

    /// <summary>
    /// The backup file is gone.
    /// </summary>
    BackupMissing,

    /// <summary>
    /// The backup file can't be read now.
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
    /// The drive has too little room, by <see cref="RestoreLibraryAsNewResult.MissingBytes"/> when that is known.
    /// </summary>
    NoSpace,

    /// <summary>
    /// The drive is formatted with FAT32, which can't hold a database of 4 GB or more.
    /// </summary>
    FileTooLarge,

    /// <summary>
    /// The folder can't be written.
    /// </summary>
    NotWritable,

    /// <summary>
    /// The new library didn't open: <see cref="RestoreLibraryAsNewResult.OpenError"/>.
    /// </summary>
    OpenFailed,
}

/// <summary>
/// The result of <see cref="RestoreLibraryAsNewCommand"/>.
/// </summary>
/// <param name="Failure">Why it wasn't restored, or <c>null</c> when it was and is open.</param>
public sealed record RestoreLibraryAsNewResult(RestoreLibraryAsNewFailure? Failure)
{
    /// <summary>
    /// Gets a value indicating whether the library was restored and is open.
    /// </summary>
    public bool Succeeded => Failure is null;

    /// <summary>
    /// Gets the folder of the new library, or of the one that is on this computer already. After
    /// <see cref="RestoreLibraryAsNewFailure.OpenFailed"/>, it's the new folder when it couldn't be deleted.
    /// </summary>
    public string? LibraryDirectory { get; init; }

    /// <summary>
    /// Gets what is wrong with the name or location.
    /// </summary>
    public LibraryLocationError? LocationError { get; init; }

    /// <summary>
    /// Gets how much more room is needed.
    /// </summary>
    public long? MissingBytes { get; init; }

    /// <summary>
    /// Gets why the new library didn't open, or <c>null</c> when only the log has it.
    /// </summary>
    public LibraryOpenError? OpenError { get; init; }

    /// <summary>
    /// Gets the library that was open before, with the work that continues when it's opened again (D1009).
    /// </summary>
    public LeftLibrary? Left { get; init; }
}

/// <summary>
/// Handles <see cref="RestoreLibraryAsNewCommand"/>.
/// </summary>
/// <param name="files">Unpacks the backup.</param>
/// <param name="locations">Looks at the folder.</param>
/// <param name="deleter">Deletes a new library that doesn't open.</param>
/// <param name="session">The open library.</param>
/// <param name="settings">App settings, with the recent libraries.</param>
/// <param name="store">Reads which library a folder holds.</param>
/// <param name="sender">Opens the library.</param>
/// <param name="logger">Logger.</param>
public sealed class RestoreLibraryAsNewCommandHandler(
    ILibraryRestoreFiles files,
    ILibraryLocations locations,
    ILibraryDeleter deleter,
    ILibrarySession session,
    ISettingsService settings,
    ILibraryStore store,
    ISender sender,
    ILogger<RestoreLibraryAsNewCommandHandler> logger) : IRequestHandler<RestoreLibraryAsNewCommand, RestoreLibraryAsNewResult>
{
    // One at a time: a second restore of the same backup finds the library that the first one made.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <inheritdoc />
    public async Task<RestoreLibraryAsNewResult> Handle(RestoreLibraryAsNewCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<RestoreLibraryAsNewResult> RunAsync(RestoreLibraryAsNewCommand request, CancellationToken cancellationToken)
    {
        if (await FindExistingAsync(request, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            return new(RestoreLibraryAsNewFailure.AlreadyOnThisComputer) { LibraryDirectory = existing };
        }

        if (LibraryLocationRules.Check(request.Name, request.ParentDirectory, locations) is { } locationError)
        {
            return new(RestoreLibraryAsNewFailure.Location) { LocationError = locationError };
        }

        var folders = NewFolders.Of(LibraryLayout.For(request.ParentDirectory, request.Name).RootDirectory);
        var succeeded = false;
        try
        {
            var result = await RestoreAsync(request, cancellationToken).ConfigureAwait(false);
            succeeded = result.Succeeded;
            return result;
        }
        finally
        {
            if (!succeeded)
            {
                folders.PutBack(logger);
            }
        }
    }

    private static RestoreLibraryAsNewFailure ToFailure(LibraryRestoreProblem problem) => problem switch
    {
        LibraryRestoreProblem.Missing => RestoreLibraryAsNewFailure.BackupMissing,
        LibraryRestoreProblem.NotReadable => RestoreLibraryAsNewFailure.BackupNotReadable,
        LibraryRestoreProblem.NotABackup => RestoreLibraryAsNewFailure.NotABackup,
        LibraryRestoreProblem.MetadataPackage => RestoreLibraryAsNewFailure.MetadataPackage,
        LibraryRestoreProblem.Damaged => RestoreLibraryAsNewFailure.BackupDamaged,
        LibraryRestoreProblem.NewerVersion => RestoreLibraryAsNewFailure.NewerVersion,
        LibraryRestoreProblem.NoSpace => RestoreLibraryAsNewFailure.NoSpace,
        LibraryRestoreProblem.FileTooLarge => RestoreLibraryAsNewFailure.FileTooLarge,
        LibraryRestoreProblem.NotWritable => RestoreLibraryAsNewFailure.NotWritable,
        LibraryRestoreProblem.AlreadyExists => RestoreLibraryAsNewFailure.Location,
        _ => RestoreLibraryAsNewFailure.Other,
    };

    // What is wrong with the file itself is said by the unpacking.
    private async Task<string?> FindExistingAsync(RestoreLibraryAsNewCommand request, CancellationToken cancellationToken)
    {
        try
        {
            if (await files.IdentifyAsync(request.BackupPath, cancellationToken).ConfigureAwait(false) is not { State: RestoreSourceState.Ok, LibraryId: { } id })
            {
                return null;
            }

            return request.AllowSecondCopy && session.Current?.Library.Id != id
                ? null
                : await KnownLibraries.FindAsync(id, session, settings, store, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task<RestoreLibraryAsNewResult> RestoreAsync(RestoreLibraryAsNewCommand request, CancellationToken cancellationToken)
    {
        string directory;
        try
        {
            var progress = request.Progress;
            progress?.Report(new RestoreLibraryProgress(RestoreLibraryStage.Unpacking, 0));
            directory = await files.CreateLibraryAsync(
                request.BackupPath,
                request.ParentDirectory,
                request.Name,
                LibraryRestorer.LeftOutJobs,
                progress is null ? null : new UnpackingProgress(progress),
                cancellationToken).ConfigureAwait(false);
        }
        catch (LibraryRestoreException exception)
        {
            logger.LogError(exception, "Couldn't restore {BackupPath} as a new library in {Location}: {Problem}", request.BackupPath, request.ParentDirectory, exception.Problem);
            return new(ToFailure(exception.Problem))
            {
                MissingBytes = exception.MissingBytes,
                LocationError = exception.Problem == LibraryRestoreProblem.AlreadyExists ? LibraryLocationError.AlreadyExists : null,
            };
        }

        // Reported before the check below, which can be slow, so Cancel isn't offered during it.
        request.Progress?.Report(new RestoreLibraryProgress(RestoreLibraryStage.Opening, Fraction: null));
        var existing = await FindExistingAsync(request, CancellationToken.None).ConfigureAwait(false);
        if (cancellationToken.IsCancellationRequested)
        {
            await TryDeleteAsync(directory).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (existing is not null)
        {
            // The user opened the library itself while the backup was unpacked.
            await TryDeleteAsync(directory).ConfigureAwait(false);
            return new(RestoreLibraryAsNewFailure.AlreadyOnThisComputer) { LibraryDirectory = existing };
        }

        OpenLibraryResult? opened = null;
        try
        {
            // Not cancelled any more: the library it opens may already have replaced the open one.
            opened = await sender.Send(new OpenLibraryCommand(directory), CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Whatever happened, a library that isn't open is deleted.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            logger.LogError(exception, "Couldn't open the restored library {Library}", directory);
        }

        if (opened is { Succeeded: true } || (session.Current is { } current && RecentLibraries.SamePath(current.Layout.RootDirectory, directory)))
        {
            logger.LogInformation("Restored {BackupPath} as {Library}", request.BackupPath, directory);
            return new(Failure: null) { LibraryDirectory = directory, Left = opened?.Left };
        }

        return new(RestoreLibraryAsNewFailure.OpenFailed)
        {
            OpenError = opened?.Error,
            LibraryDirectory = await TryDeleteAsync(directory).ConfigureAwait(false) ? null : directory,
        };
    }

    // The folder is the command's own: unpacking refuses one that has something in it.
    private async Task<bool> TryDeleteAsync(string directory)
    {
        try
        {
            return (await deleter.DeleteAsync(directory, CancellationToken.None).ConfigureAwait(false)).FolderRemoved;
        }
        catch (Exception exception) when (exception is LibraryOpenException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Couldn't delete the restored library {Library}, which isn't used", directory);
            return false;
        }
    }

    /// <summary>
    /// The folders a new library makes, so a failure leaves the ones that were there, and no others.
    /// </summary>
    /// <param name="Library">The library's folder.</param>
    /// <param name="Existed">Whether it was there, empty.</param>
    /// <param name="Missing">The folders above it that weren't there, innermost first.</param>
    private sealed record NewFolders(string Library, bool Existed, IReadOnlyList<string> Missing)
    {
        public static NewFolders Of(string library)
        {
            var missing = new List<string>();
            for (var folder = Path.GetDirectoryName(library); folder is not null && !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
            {
                missing.Add(folder);
            }

            return new NewFolders(library, Directory.Exists(library), missing);
        }

        public void PutBack(ILogger logger)
        {
            try
            {
                if (Existed)
                {
                    Directory.CreateDirectory(Library);
                }

                foreach (var folder in Missing.Where(Directory.Exists))
                {
                    if (Directory.EnumerateFileSystemEntries(folder).Any())
                    {
                        return;
                    }

                    // Not recursive, so it can't take anything with it.
                    Directory.Delete(folder);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "Couldn't put the folders around {Library} back", Library);
            }
        }
    }
}
