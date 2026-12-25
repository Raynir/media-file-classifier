using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

/// <summary>
/// Deletes, in the background after a library opens, what restores and undone imports kept longer than
/// <see cref="LibraryRestorer.UndoPeriod"/>, and what a restore the app didn't survive left. Checking a large database
/// takes a while; closing the library stops it.
/// </summary>
/// <param name="files">Finds and deletes the files.</param>
/// <param name="work">Stops it before the library closes.</param>
/// <param name="logger">Logger.</param>
public sealed class KeptLibraryCleanup(ILibraryRestoreFiles files, LibraryWorkRegistry work, ILogger<KeptLibraryCleanup> logger)
{
    /// <summary>
    /// Gets held while a restore uses the folder it unpacks into, so the clean-up doesn't take it for a leftover.
    /// </summary>
    internal SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>
    /// Gets the last clean-up, which never fails.
    /// </summary>
    public Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Starts cleaning up a library that was just opened.
    /// </summary>
    /// <param name="library">The open library.</param>
    public void Start(IOpenLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);

        // Registered here, not in the task, so a library that closes at once waits for it too.
        var running = work.Begin(library, LibraryWorkKind.CleanUp);
        Running = Task.Run(() => RunAsync(library.Layout, running));
    }

    private async Task RunAsync(LibraryLayout layout, LibraryWork running)
    {
        using (running)
        {
            try
            {
                if (await Gate.WaitAsync(0).ConfigureAwait(false))
                {
                    try
                    {
                        await files.DeleteUnfinishedAsync(layout).ConfigureAwait(false);
                    }
                    finally
                    {
                        Gate.Release();
                    }
                }

                await files.DeleteExpiredAsync(layout, LibraryRestorer.UndoPeriod, running.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The library closes. The next open starts over.
            }
#pragma warning disable CA1031 // Housekeeping: the next open tries again.
            catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
            {
                logger.LogWarning(exception, "Couldn't delete the expired backups of {Library}", layout.RootDirectory);
            }
        }
    }
}
