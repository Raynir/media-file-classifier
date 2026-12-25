using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Libraries.CheckFolderAvailability;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediaFileClassifier.UseCases.LibraryPackages.WaitingImport;
using MediaFileClassifier.UseCases.LibraryPackages.ExpireImportBackups;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.OpenLibrary;

/// <summary>
/// Opens a library: checks the folder, takes the lock, migrates an older schema after a backup, makes it the open
/// library and puts it first in the recent list (E02-S02-T01). Then its folders are checked, so the unreachable ones
/// show as Offline (E02-S03-T05).
/// </summary>
/// <param name="LibraryDirectory">The <c>&lt;name&gt;.mfc</c> folder.</param>
/// <param name="Progress">Told when a migration starts, or <c>null</c>.</param>
public sealed record OpenLibraryCommand(string LibraryDirectory, IProgress<LibraryOpenStage>? Progress = null) : IRequest<OpenLibraryResult>
{
    /// <summary>
    /// Gets a value indicating whether another library that is open stays open, so this one isn't opened:
    /// <see cref="OpenLibraryResult.OtherIsOpen"/>. For opening a library again after its data was replaced.
    /// </summary>
    public bool KeepOther { get; init; }
}

/// <summary>
/// Outcome of opening a library.
/// </summary>
/// <param name="LibraryDirectory">The library folder.</param>
/// <param name="Error">Why it didn't open, or <c>null</c> if it did.</param>
/// <param name="BackupPath">After <see cref="LibraryOpenError.MigrationFailed"/>, the backup that can be restored.</param>
public sealed record OpenLibraryResult(string LibraryDirectory, LibraryOpenError? Error, string? BackupPath = null)
{
    /// <summary>
    /// Gets a value indicating whether the library is open, or stays closed because <see cref="OtherIsOpen"/>.
    /// </summary>
    public bool Succeeded => Error is null;

    /// <summary>
    /// Gets a value indicating whether the library wasn't opened because another one is open
    /// (<see cref="OpenLibraryCommand.KeepOther"/>).
    /// </summary>
    public bool OtherIsOpen { get; init; }

    /// <summary>
    /// Gets the library that was open before, with the work that continues when it's opened again (D1009), or
    /// <see langword="null"/> when none was open or this library was open already.
    /// </summary>
    public LeftLibrary? Left { get; init; }

    /// <summary>
    /// Gets the metadata import that waits in the opened library because processing is paused (D1010), or
    /// <see langword="null"/>.
    /// </summary>
    public WaitingMetadataImport? WaitingImport { get; init; }
}

/// <summary>
/// Handles <see cref="OpenLibraryCommand"/>.
/// </summary>
/// <param name="store">Opens library folders.</param>
/// <param name="switcher">Makes it the open library.</param>
/// <param name="settings">App settings, with the recent-libraries list.</param>
/// <param name="timeProvider">The clock.</param>
/// <param name="logger">Logger.</param>
/// <param name="sender">Checks the folders, or <c>null</c> to skip that.</param>
/// <param name="cleanup">Deletes expired data that restores replaced, or <c>null</c> to skip that.</param>
public sealed class OpenLibraryCommandHandler(
    ILibraryStore store,
    LibrarySwitcher switcher,
    ISettingsService settings,
    TimeProvider timeProvider,
    ILogger<OpenLibraryCommandHandler> logger,
    ISender? sender = null,
    KeptLibraryCleanup? cleanup = null) : IRequestHandler<OpenLibraryCommand, OpenLibraryResult>
{
    /// <inheritdoc />
    public async Task<OpenLibraryResult> Handle(OpenLibraryCommand request, CancellationToken cancellationToken)
    {
        var directory = request.LibraryDirectory;
        LibrarySwitch opened;
        try
        {
            opened = await switcher.SwitchAsync(directory, token => store.OpenAsync(directory, request.Progress, token), request.KeepOther, cancellationToken).ConfigureAwait(false);
        }
        catch (LibraryOpenException ex)
        {
            logger.LogWarning(ex, "Couldn't open library {Library}: {Error}", directory, ex.Error);
            return new OpenLibraryResult(directory, ex.Error, ex.BackupPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Couldn't open library {Library}", directory);
            return new OpenLibraryResult(directory, LibraryOpenError.NotWritable);
        }

        if (!opened.Changed)
        {
            return new OpenLibraryResult(directory, Error: null)
            {
                OtherIsOpen = request.KeepOther && !RecentLibraries.SamePath(opened.Library.Layout.RootDirectory, directory),
            };
        }

        var library = opened.Library;
        logger.LogInformation("Opened library {Library}", library.Layout.RootDirectory);
        try
        {
            RecentLibraries.Record(settings, library, timeProvider.GetUtcNow());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The library is open; only the recent list misses it.
            logger.LogWarning(ex, "Couldn't add library {Library} to the recent libraries", library.Layout.RootDirectory);
        }

        WaitingMetadataImport? waitingImport = null;
        if (sender is not null)
        {
            waitingImport = await FindWaitingImportAsync(sender, library).ConfigureAwait(false);

            // It doesn't throw.
            await sender.Send(new ExpireImportBackupsCommand(), CancellationToken.None).ConfigureAwait(false);
            try
            {
                await sender.Send(new CheckFolderAvailabilityCommand(), cancellationToken).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Another library was opened meanwhile. The folders are checked when this one opens again.
                logger.LogInformation("The folder check of {Library} ended with the library", library.Layout.RootDirectory);
            }
#pragma warning disable CA1031 // The library is open: a caller told otherwise would put another database in place.
            catch (Exception ex) when (ex is not OutOfMemoryException && !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
#pragma warning restore CA1031
            {
                logger.LogWarning(ex, "Couldn't check the folders of {Library}", library.Layout.RootDirectory);
            }
        }

        cleanup?.Start(library);
        return new OpenLibraryResult(library.Layout.RootDirectory, Error: null) { Left = opened.Left, WaitingImport = waitingImport };
    }

    private async Task<WaitingMetadataImport?> FindWaitingImportAsync(ISender sender, IOpenLibrary library)
    {
        try
        {
            return await sender.Send(new GetWaitingMetadataImportQuery(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The library is open; only the message about the import is missing.
            logger.LogWarning(ex, "Couldn't look for a waiting metadata import in {Library}", library.Layout.RootDirectory);
            return null;
        }
    }
}
