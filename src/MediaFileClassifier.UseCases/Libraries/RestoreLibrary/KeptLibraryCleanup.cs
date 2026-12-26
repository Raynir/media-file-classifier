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
/// <param name="session">Tells whether the library is still open.</param>
/// <param name="files">Finds and deletes the files.</param>
/// <param name="work">Stops it before the library closes.</param>
/// <param name="logger">Logger.</param>
public sealed class KeptLibraryCleanup(ILibrarySession session, ILibraryRestoreFiles files, LibraryWorkRegistry work, ILogger<KeptLibraryCleanup> logger)
{
    private volatile LibraryWork? current;

    // Never disposed: a clean-up may still release it while the app shuts down.
    private SemaphoreSlim Gate { get; } = new(1, 1);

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
        if (!ReferenceEquals(session.Current, library))
        {
            // It closed before this was registered, so nothing would stop the clean-up.
            running.Dispose();
            return;
        }

        current = running;
        Running = Task.Run(() => RunAsync(library.Layout, running));
    }

    /// <summary>
    /// Stops a clean-up and keeps others waiting while a restore or undo runs: it unpacks into a folder that looks like a
    /// leftover, and may read data that has expired. A clean-up that starts meanwhile runs after it.
    /// </summary>
    /// <param name="cancellationToken">Cancels the waiting.</param>
    /// <returns>Lets clean-ups run again when disposed.</returns>
    internal async Task<IDisposable> PauseAsync(CancellationToken cancellationToken)
    {
        current?.Cancel();
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Pause(Gate);
    }

    private async Task RunAsync(LibraryLayout layout, LibraryWork running)
    {
        using (running)
        {
            try
            {
                await Gate.WaitAsync(running.Token).ConfigureAwait(false);
                try
                {
                    await files.DeleteUnfinishedAsync(layout).ConfigureAwait(false);
                    await files.DeleteExpiredAsync(layout, LibraryRestorer.UndoPeriod, running.Token).ConfigureAwait(false);
                }
                finally
                {
                    Gate.Release();
                }
            }
            catch (OperationCanceledException)
            {
                // The library closes or a restore starts. The next open starts over.
            }
#pragma warning disable CA1031 // Housekeeping: the next open tries again.
            catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
            {
                logger.LogWarning(exception, "Couldn't delete the expired backups of {Library}", layout.RootDirectory);
            }
        }
    }

    private sealed class Pause(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
