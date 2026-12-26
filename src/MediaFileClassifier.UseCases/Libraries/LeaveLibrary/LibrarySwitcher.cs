using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.LeaveLibrary;

/// <summary>
/// The one way to change the open library (E02-S08-T02). The next library is opened before the open one closes, so one
/// that can't be opened leaves the open library and its work alone (D1012). Then the work that can't continue later is
/// stopped, and the session stops the jobs and closes the library. Switches run one after the other.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="store">Opens the previous library again when the next one fails late.</param>
/// <param name="work">The running work that isn't a job.</param>
/// <param name="exports">Knows which export jobs can still run.</param>
/// <param name="clock">The clock.</param>
/// <param name="logger">Logger.</param>
/// <param name="jobs">The job system, or <see langword="null"/> where nothing is processed in the background.</param>
/// <param name="batcher">Holds new items until they are queued for analysis, or <see langword="null"/> for none.</param>
public sealed partial class LibrarySwitcher(
    ILibrarySession session,
    ILibraryStore store,
    LibraryWorkRegistry work,
    PackageExports exports,
    TimeProvider clock,
    ILogger<LibrarySwitcher> logger,
    IJobSystem? jobs = null,
    AutoAnalyzeBatcher? batcher = null) : IDisposable
{
    // As long as the scheduler gives its running work.
    private static readonly TimeSpan StopGracePeriod = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim gate = new(1, 1);

    // Taken before the gate, for a whole switch or for work that switches several times.
    private readonly SemaphoreSlim turn = new(1, 1);
    private readonly AsyncLocal<Turn?> ownTurn = new();

    /// <summary>
    /// Runs work that closes the open library and opens it again, such as undoing a metadata import. It can be nested. Any other switch or
    /// close waits until it has ended; the work's own ones don't, because they run in its asynchronous flow.
    /// </summary>
    /// <typeparam name="T">What the work gives.</typeparam>
    /// <param name="run">The work. It must read the open library itself, since a switch may have been waited for.</param>
    /// <param name="cancellationToken">Cancels the wait for a switch that is running.</param>
    /// <returns>The work's result.</returns>
    public async Task<T> RunUninterruptedAsync<T>(Func<Task<T>> run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        using var taken = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);
        if (taken is not null)
        {
            ownTurn.Value = taken;
        }

        return await run().ConfigureAwait(false);
    }

    /// <inheritdoc cref="SwitchAsync(string?, Func{CancellationToken, Task{IOpenLibrary}}, bool, CancellationToken)" />
    public Task<LibrarySwitch> SwitchAsync(string? directory, Func<CancellationToken, Task<IOpenLibrary>> open, CancellationToken cancellationToken) =>
        SwitchAsync(directory, open, keepOther: false, cancellationToken);

    /// <summary>
    /// Opens a library and makes it the open one.
    /// </summary>
    /// <param name="directory">The library's folder when it exists already, so nothing happens if it's the open one; <see langword="null"/> for a new library.</param>
    /// <param name="open">Opens or creates the library. What it throws goes to the caller, and the open library stays open.</param>
    /// <param name="keepOther">Whether another library that is open stays open; then nothing happens.</param>
    /// <param name="cancellationToken">Cancels the opening. Once the library is open, the switch runs to its end.</param>
    /// <returns>The open library, and the one it replaced.</returns>
    /// <exception cref="LibraryOpenException">The library opened, but can't be used. The one open before is open again.</exception>
    public async Task<LibrarySwitch> SwitchAsync(string? directory, Func<CancellationToken, Task<IOpenLibrary>> open, bool keepOther, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(open);

        using var taken = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = session.Current;
            if (previous is not null && (keepOther || (directory is not null && RecentLibraries.SamePath(previous.Layout.RootDirectory, directory))))
            {
                return new LibrarySwitch(previous, Left: null, Changed: false);
            }

            var next = await open(cancellationToken).ConfigureAwait(false);
            LeftLibrary? left = null;
            try
            {
                // Its first write, which starting its jobs does again: if it fails, the open library hasn't been touched.
                var requeued = await next.Jobs.RequeueRunningAsync(clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
                if (requeued > 0)
                {
                    LogRequeued(requeued, next.Layout.RootDirectory);
                }
            }
            catch (Exception exception)
            {
                await next.DisposeAsync().ConfigureAwait(false);
                throw Unusable(next, exception);
            }

            IDisposable? stopped = null;
            try
            {
                if (previous is not null)
                {
                    // Counted first: cancelled work still counts until it has settled.
                    left = new LeftLibrary(previous.Layout.RootDirectory, previous.Library.Name, await TryCountContinuingAsync(previous).ConfigureAwait(false));
                    stopped = await StopLostWorkAsync(previous).ConfigureAwait(false);
                }

                await session.SetCurrentAsync(next).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                await ReturnToAsync(previous, next).ConfigureAwait(false);
                throw Unusable(next, exception);
            }
            finally
            {
                stopped?.Dispose();
            }

            return new LibrarySwitch(next, left, Changed: true);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Closes the open library, stopping its work, e.g. before it's deleted or its database is replaced.
    /// </summary>
    /// <param name="library">
    /// The library to close, also when it was closed and opened again meanwhile. Nothing happens when another one is open.
    /// </param>
    /// <returns>A task that completes when the library is closed and its lock released.</returns>
    public async Task CloseAsync(IOpenLibrary library)
    {
        using var taken = await TakeTurnAsync(CancellationToken.None).ConfigureAwait(false);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (session.Current is { } current && RecentLibraries.SamePath(current.Layout.RootDirectory, library.Layout.RootDirectory))
            {
                using var stopped = await StopLostWorkAsync(current).ConfigureAwait(false);
                await session.SetCurrentAsync(null).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Gets what closing the open library would do to its work.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The work, or <see langword="null"/> when no library is open.</returns>
    public async Task<LeaveLibraryStatus?> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        if (session.Current is not { } library)
        {
            return null;
        }

        try
        {
            var exporting = await FindExportsAsync(library, cancellationToken).ConfigureAwait(false);
            return new LeaveLibraryStatus(
                library.Layout.RootDirectory,
                library.Library.Name,
                exporting.Count > 0 ? [LibraryWorkKind.MetadataExport, .. work.GetRunning(library)] : work.GetRunning(library),
                await CountContinuingAsync(library, exporting, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A library that can't be read, e.g. because its drive is gone, can still be left.
            LogNotCounted(exception, library.Layout.RootDirectory);
            return new LeaveLibraryStatus(library.Layout.RootDirectory, library.Library.Name, work.GetRunning(library), ContinuingItems: 0);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        gate.Dispose();
        turn.Dispose();
    }

    // Null in the flow of work that has the turn already. A task it left running keeps the ended turn, which counts for nothing.
    private async Task<Turn?> TakeTurnAsync(CancellationToken cancellationToken)
    {
        if (ownTurn.Value is { HasEnded: false })
        {
            return null;
        }

        await turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Turn(turn);
    }

    private static LibraryOpenException Unusable(IOpenLibrary library, Exception exception) =>
        exception as LibraryOpenException ?? new LibraryOpenException(LibraryOpenError.NotWritable, library.Layout.RootDirectory, exception);

    private async Task<IDisposable> StopLostWorkAsync(IOpenLibrary library)
    {
        var stopped = work.StopAsync(library);

        // Marked as cancelled before the jobs can stop below: an export stopped first would be put back in the queue.
        var cancelling = await BeginCancelExportsAsync(library).ConfigureAwait(false);
        var ended = Task.WhenAll(stopped, cancelling);
        if (jobs is not null && await Task.WhenAny(ended, Task.Delay(StopGracePeriod, clock)).ConfigureAwait(false) != ended)
        {
            // What it still writes can wait behind one long write of a job, such as the merge of a metadata import, which
            // ends only when the jobs stop.
            try
            {
                await jobs.StopAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                LogJobsNotStopped(exception, library.Layout.RootDirectory);
            }
        }

        try
        {
            await cancelling.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // A damaged library must still close; the export starts over then.
            LogExportNotCancelled(exception, library.Layout.RootDirectory);
        }

        return await stopped.ConfigureAwait(false);
    }

    // Ends when the exports are found and told to stop; the task it gives ends when that is stored.
    private async Task<Task> BeginCancelExportsAsync(IOpenLibrary library)
    {
        var scheduler = jobs?.Current is { } current && ReferenceEquals(current.Library, library) ? current : null;
        try
        {
            // Cancelled for good, so they don't start over when the library is opened again (D1009).
            var exporting = await FindExportsAsync(library, CancellationToken.None).ConfigureAwait(false);
            return Task.WhenAll([.. exporting.Select(job => scheduler is not null
                ? scheduler.CancelJobAsync(job.Id, CancellationToken.None)
                : library.Jobs.CancelJobAsync(job.Id, clock.GetUtcNow(), CancellationToken.None))]);
        }
        catch (Exception exception)
        {
            return Task.FromException(exception);
        }
    }

    // The number the quit confirmation shows, without the exports, which don't continue.
    private async Task<int> CountContinuingAsync(IOpenLibrary library, IReadOnlyList<ProcessingJob> exporting, CancellationToken cancellationToken)
    {
        var pending = await library.Jobs.CountPendingAsync(cancellationToken).ConfigureAwait(false);

        // A paused job's work isn't in the count.
        var ids = exporting.Where(job => job.State is not (ProcessingJobState.Paused or ProcessingJobState.WaitingForModel)).Select(job => job.Id).ToList();
        if (ids.Count > 0)
        {
            var counts = await library.Jobs.CountUnfinishedWorkAsync(cancellationToken).ConfigureAwait(false);
            pending -= counts.Where(count => ids.Contains(count.JobId) && count.State is WorkItemState.Queued or WorkItemState.Running).Sum(count => count.Count);
        }

        // Imported just now, and queued for analysis before the library closes.
        return Math.Max(0, pending) + (batcher?.CountHeld(library) ?? 0);
    }

    private async Task<int> TryCountContinuingAsync(IOpenLibrary library)
    {
        try
        {
            var exporting = await FindExportsAsync(library, CancellationToken.None).ConfigureAwait(false);
            return await CountContinuingAsync(library, exporting, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // Only the message about it is missing.
            LogNotCounted(exception, library.Layout.RootDirectory);
            return 0;
        }
    }

    // The exports of this app run. One left over from an earlier run can't run any more, so nothing is lost with it.
    private async Task<IReadOnlyList<ProcessingJob>> FindExportsAsync(IOpenLibrary library, CancellationToken cancellationToken)
    {
        var found = new List<ProcessingJob>();
        foreach (var job in await library.Jobs.GetUnfinishedJobsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (job.Type == PackageExportJobs.Job
                && (await library.Jobs.GetWorkItemsAsync(job.Id, cancellationToken).ConfigureAwait(false))
                    .Any(item => Guid.TryParse(item.Payload, out var id) && exports.Find(id) is not null))
            {
                found.Add(job);
            }
        }

        return found;
    }

    private async Task ReturnToAsync(IOpenLibrary? previous, IOpenLibrary next)
    {
        if (ReferenceEquals(session.Current, previous))
        {
            // It hasn't closed, but its jobs may have stopped.
            await next.DisposeAsync().ConfigureAwait(false);
            if (previous is not null && jobs is { Current: null })
            {
                await jobs.StartAsync(previous).ConfigureAwait(false);
            }

            return;
        }

        var directory = previous?.Layout.RootDirectory;
        try
        {
            var reopened = directory is null ? null : await store.OpenAsync(directory, CancellationToken.None).ConfigureAwait(false);
            await session.SetCurrentAsync(reopened).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogNotReturned(exception, directory);
            await session.SetCurrentAsync(null).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} interrupted work items of {Library} were put back in the queue")]
    private partial void LogRequeued(int count, string library);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The metadata export of {Library} couldn't be cancelled before the library closed")]
    private partial void LogExportNotCancelled(Exception exception, string library);

    [LoggerMessage(Level = LogLevel.Error, Message = "The jobs of {Library} couldn't be stopped before it closed")]
    private partial void LogJobsNotStopped(Exception exception, string library);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't count the pending work of {Library}")]
    private partial void LogNotCounted(Exception exception, string library);

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't open {Library} again after the next library failed")]
    private partial void LogNotReturned(Exception exception, string? library);

    private sealed class Turn(SemaphoreSlim turn) : IDisposable
    {
        private volatile bool hasEnded;

        public bool HasEnded => hasEnded;

        public void Dispose()
        {
            hasEnded = true;
            turn.Release();
        }
    }
}

/// <summary>
/// Outcome of <see cref="LibrarySwitcher.SwitchAsync(string?, Func{CancellationToken, Task{IOpenLibrary}}, bool, CancellationToken)"/>.
/// </summary>
/// <param name="Library">The open library.</param>
/// <param name="Left">The library it replaced, or <see langword="null"/> if none was open.</param>
/// <param name="Changed">Whether another library was opened; <see langword="false"/> when it was the open one already.</param>
public sealed record LibrarySwitch(IOpenLibrary Library, LeftLibrary? Left, bool Changed);
