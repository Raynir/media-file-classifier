using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

/// <summary>
/// The part a restore and its undo share: closes the open library, has its data replaced, opens it again, and puts the
/// old data back when that fails. Once the library is closed nothing cancels it.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="switcher">Closes the open library, stopping its work.</param>
/// <param name="files">Moves the files.</param>
/// <param name="cleanup">Keeps off the unpacked files meanwhile.</param>
/// <param name="imports">The state of the metadata imports, which belongs to the replaced data.</param>
/// <param name="logger">Logger.</param>
public sealed class LibraryRestorer(
    ILibrarySession session,
    LibrarySwitcher switcher,
    ILibraryRestoreFiles files,
    KeptLibraryCleanup cleanup,
    PackageImports imports,
    ILogger<LibraryRestorer> logger)
{
    /// <summary>
    /// Gets how long replaced data is kept, and a restore can be undone (D1016).
    /// </summary>
    public static TimeSpan UndoPeriod { get; } = TimeSpan.FromDays(14);

    /// <summary>
    /// Gets the job types whose unfinished jobs a restore doesn't bring back.
    /// </summary>
    internal static IReadOnlyList<string> LeftOutJobs { get; } = [PackageImportJobs.Job, PackageExportJobs.Job];

    /// <summary>
    /// Runs one restore or undo of the open library at a time, and none while a metadata import is unfinished or its
    /// matches are resolved.
    /// </summary>
    /// <param name="run">What to do with the open library.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Its result.</returns>
    internal async Task<RestoreFromBackupResult> RunExclusiveAsync(
        Func<IOpenLibrary, Task<RestoreFromBackupResult>> run,
        CancellationToken cancellationToken)
    {
        // Held to the end: a metadata import that starts now is refused.
        if (!await PackageResolveLock.Gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return new(RestoreFromBackupFailure.Busy);
        }

        try
        {
            if (session.Current is not { } library)
            {
                return new(RestoreFromBackupFailure.NoLibrary);
            }

            if (await HasUnfinishedImportAsync(library, cancellationToken).ConfigureAwait(false))
            {
                return new(RestoreFromBackupFailure.ImportRunning);
            }

            await cleanup.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await run(library).ConfigureAwait(false);
            }
            finally
            {
                cleanup.Gate.Release();
            }
        }
        finally
        {
            PackageResolveLock.Gate.Release();
        }
    }

    /// <summary>
    /// Replaces the data of the open library.
    /// </summary>
    /// <param name="library">The open library.</param>
    /// <param name="replace">Replaces the files of the closed library.</param>
    /// <param name="returnTo">For an undo, the kept data that <paramref name="replace"/> uses.</param>
    /// <param name="sender">Opens the library.</param>
    /// <param name="progress">Receives the steps, or <c>null</c>.</param>
    /// <returns>How it ended.</returns>
    internal async Task<RestoreFromBackupResult> ReplaceAsync(
        IOpenLibrary library,
        Func<Task<KeptLibraryData>> replace,
        KeptLibraryData? returnTo,
        ISender sender,
        IProgress<RestoreLibraryProgress>? progress)
    {
        if (!ReferenceEquals(session.Current, library))
        {
            // Another library was opened while the backup was unpacked.
            return new(RestoreFromBackupFailure.NoLibrary);
        }

        var layout = library.Layout;
        KeptLibraryData? kept = null;
        try
        {
            Report(progress, RestoreLibraryStage.Closing);
            await switcher.CloseAsync(library).ConfigureAwait(false);
            Report(progress, RestoreLibraryStage.Replacing);
            kept = await replace().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The library is closed: whatever happened, it's opened again.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            logger.LogError(exception, "Couldn't replace the data of {Library}", layout.RootDirectory);
        }

        Report(progress, RestoreLibraryStage.Opening);
        var opened = await OpenAsync(layout.RootDirectory, sender).ConfigureAwait(false);
        if (kept is null)
        {
            return opened.Succeeded
                ? new(RestoreFromBackupFailure.NotReplaced)
                : new(RestoreFromBackupFailure.NotPutBack) { DataPath = files.FindDatabase(layout) };
        }

        if (opened.Succeeded)
        {
            imports.Forget();
            return new(Failure: null) { Kept = kept };
        }

        try
        {
            await files.PutBackAsync(layout, kept, returnTo).ConfigureAwait(false);
            DeleteUpdateCopy(opened.BackupPath);
        }
#pragma warning disable CA1031 // The result says where the data is.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            logger.LogError(exception, "Couldn't put the data {Kept} back into {Library}", kept.DatabasePath, layout.RootDirectory);
            return new(RestoreFromBackupFailure.NotPutBack) { DataPath = File.Exists(kept.DatabasePath) ? kept.DatabasePath : files.FindDatabase(layout) };
        }

        return (await OpenAsync(layout.RootDirectory, sender).ConfigureAwait(false)).Succeeded
            ? new(RestoreFromBackupFailure.OpenFailed)
            : new(RestoreFromBackupFailure.NotPutBack) { DataPath = files.FindDatabase(layout) };
    }

    // A caller's progress that fails must not leave the library closed.
    private void Report(IProgress<RestoreLibraryProgress>? progress, RestoreLibraryStage stage)
    {
        try
        {
            progress?.Report(new RestoreLibraryProgress(stage, Fraction: null));
        }
#pragma warning disable CA1031
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "Couldn't report the restore step {Stage}", stage);
        }
    }

    private async Task<OpenLibraryResult> OpenAsync(string directory, ISender sender)
    {
        try
        {
            var opened = await sender.Send(new OpenLibraryCommand(directory), CancellationToken.None).ConfigureAwait(false);
            if (!opened.Succeeded)
            {
                logger.LogError("The library {Library} didn't open after its data was replaced: {Error}", directory, opened.Error);
            }

            return opened;
        }
#pragma warning disable CA1031 // E.g. SQLite's own errors on a damaged database.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            logger.LogError(exception, "The library {Library} didn't open after its data was replaced", directory);
            return new OpenLibraryResult(directory, LibraryOpenError.NotWritable);
        }
    }

    // The copy that the failed update of the restored database made; the backup itself is still there.
    private void DeleteUpdateCopy(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Couldn't delete {Path}", path);
        }
    }

    private async Task<bool> HasUnfinishedImportAsync(IOpenLibrary library, CancellationToken cancellationToken)
    {
        try
        {
            return (await library.Jobs.GetUnfinishedJobsAsync(cancellationToken).ConfigureAwait(false)).Any(job => job.Type == PackageImportJobs.Job);
        }
#pragma warning disable CA1031 // A damaged library must still be replaceable; then no import can run either.
        catch (Exception exception) when (exception is not OutOfMemoryException and not OperationCanceledException)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "Couldn't read the jobs of {Library}", library.Layout.RootDirectory);
            return false;
        }
    }
}
