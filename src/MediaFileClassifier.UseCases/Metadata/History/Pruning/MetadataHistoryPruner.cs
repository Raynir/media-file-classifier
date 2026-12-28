using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Metadata.History.Pruning;

/// <summary>
/// Deletes the edit history that is older than the library keeps it (MFC-533): soon after the library opens, and once a
/// day while it's open. Nothing tells the user (D1170).
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="clock">Clock.</param>
/// <param name="work">Lets a library that closes stop a run and wait for it.</param>
/// <param name="logger">Logger.</param>
public sealed class MetadataHistoryPruner(ILibrarySession session, TimeProvider clock, LibraryWorkRegistry work, ILogger<MetadataHistoryPruner> logger) : IDisposable
{
    /// <summary>
    /// The wait after a library opens, which leaves the disk to the start.
    /// </summary>
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The time between two runs.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly Lock gate = new();
    private IOpenLibrary? followed;
    private CancellationTokenSource? stop;

    /// <summary>
    /// Starts to follow the open library.
    /// </summary>
    public void Start()
    {
        session.CurrentChanged += OnCurrentChanged;
        Follow(session.Current);
    }

    /// <summary>
    /// Deletes what the library's setting no longer keeps.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of changed values deleted, or <see langword="null"/> if the library closes. The next run goes on.</returns>
    public Task<int?> PruneAsync(IOpenLibrary library, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);

        // Also with "Forever": a run stopped before can have left rows, and then nothing is older than the earliest time.
        var cutoff = library.Library.Settings.HistoryRetention.CutoffAt(clock.GetUtcNow()) ?? DateTimeOffset.UnixEpoch;
        return RunAsync(library, token => library.MetadataHistory.PruneAsync(cutoff, token), cancellationToken);
    }

    /// <summary>
    /// Deletes the whole history but what is running, and lets it start now.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of changed values deleted, or <see langword="null"/> if the library closes. The next run goes on.</returns>
    public Task<int?> ClearAsync(IOpenLibrary library, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);

        return RunAsync(library, token => library.MetadataHistory.ClearAsync(library.Library, clock.GetUtcNow(), token), cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        session.CurrentChanged -= OnCurrentChanged;
        Follow(null);
    }

    private void OnCurrentChanged(object? sender, EventArgs e) => Follow(session.Current);

    private void Follow(IOpenLibrary? library)
    {
        lock (gate)
        {
            if (ReferenceEquals(followed, library))
            {
                return;
            }

            stop?.Cancel();
            stop?.Dispose();
            stop = null;
            followed = library;
            if (library is not null)
            {
                stop = new CancellationTokenSource();
                var token = stop.Token;
                _ = Task.Run(() => RepeatAsync(library, token), CancellationToken.None);
            }
        }
    }

    private async Task RepeatAsync(IOpenLibrary library, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(StartDelay, clock, cancellationToken).ConfigureAwait(false);
            while (true)
            {
                try
                {
                    if (await PruneAsync(library, cancellationToken).ConfigureAwait(false) is > 0 and var count)
                    {
                        logger.LogInformation("Deleted {Count} old changes from the edit history", count);
                    }
                }
#pragma warning disable CA1031 // Housekeeping: the next run tries again.
                catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
#pragma warning restore CA1031
                {
                    logger.LogWarning(exception, "Couldn't delete the old edit history");
                }

                await Task.Delay(Interval, clock, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The library closed.
        }
    }

    private async Task<int?> RunAsync(IOpenLibrary library, Func<CancellationToken, Task<int>> prune, CancellationToken cancellationToken)
    {
        using var running = work.Begin(library, LibraryWorkKind.CleanUp, cancellationToken);
        if (!ReferenceEquals(session.Current, library))
        {
            return null;
        }

        try
        {
            return await prune(running.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
