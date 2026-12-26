using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Pairs;

/// <summary>
/// Keeps the pairs of the open library current while its files change (E03-S08-T06): each change of the items runs
/// <see cref="ItemPairUpdater"/> shortly after, and opening a library works off what was left. A RAW file that is shown on
/// its own again is analyzed like a new item.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="updater">Updates the pairs.</param>
/// <param name="clock">The clock the delay runs on.</param>
/// <param name="logger">Logger.</param>
/// <param name="jobs">The background processing of the library.</param>
/// <param name="analysis">Queues items for automatic analysis.</param>
/// <param name="delay">How long to collect changes before an update; <see cref="DefaultDelay"/> when <c>null</c>.</param>
public sealed partial class ItemPairMaintainer(
    ILibrarySession session,
    ItemPairUpdater updater,
    TimeProvider clock,
    ILogger<ItemPairMaintainer> logger,
    IJobSystem? jobs = null,
    AutoAnalyzeBatcher? analysis = null,
    TimeSpan? delay = null) : IDisposable
{
    /// <summary>
    /// How long changes are collected before the pairs are updated. Files moved or removed together arrive within it, so
    /// their pair isn't taken apart in between.
    /// </summary>
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromSeconds(1);

    private readonly Lock gate = new();
    private readonly TimeSpan wait = delay ?? DefaultDelay;
    private Attached? attached;
    private int started;

    /// <summary>
    /// Starts following the open library and the ones opened later. Calling it again does nothing.
    /// </summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 0)
        {
            session.CurrentChanged += OnCurrentChanged;
            Attach(session.Current);
        }
    }

    /// <summary>
    /// Waits until no update is running or waiting.
    /// </summary>
    /// <returns>The task.</returns>
    public async Task IdleAsync()
    {
        while (true)
        {
            Task? running;
            lock (gate)
            {
                running = attached?.Running;
            }

            if (running is null)
            {
                return;
            }

            await running.ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        session.CurrentChanged -= OnCurrentChanged;
        Attach(null);
    }

    private void OnCurrentChanged(object? sender, EventArgs e) => Attach(session.Current);

    private void Attach(IOpenLibrary? library)
    {
        Attached? old;
        Attached? current;
        lock (gate)
        {
            if (ReferenceEquals(attached?.Library, library))
            {
                return;
            }

            old = attached;
            attached = current = library is null ? null : new Attached(this, library);
        }

        old?.Dispose();
        current?.Start();
    }

    private async Task UpdateAsync(IOpenLibrary library, CancellationToken cancellationToken)
    {
        await Task.Delay(wait, clock, cancellationToken).ConfigureAwait(false);
        var toAnalyze = new List<Id<MediaItem>>();
        try
        {
            await updater.UpdateAsync(library, toAnalyze, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (analysis is not null && jobs?.Current is { } scheduler && ReferenceEquals(scheduler.Library, library))
            {
                foreach (var itemId in toAnalyze)
                {
                    analysis.Add(scheduler, itemId);
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Updating the RAW and JPEG pairs failed; the next change of the items tries again")]
    private partial void LogFailed(Exception exception);

    private sealed class Attached(ItemPairMaintainer owner, IOpenLibrary library) : IDisposable
    {
        private readonly CancellationTokenSource stopping = new();
        private bool requested;
        private bool disposed;

        public IOpenLibrary Library => library;

        // Read and written under the owner's lock.
        public Task? Running { get; private set; }

        public void Start()
        {
            library.Items.Changed += OnItemsChanged;
            Request();
        }

        public void Dispose()
        {
            library.Items.Changed -= OnItemsChanged;
            lock (owner.gate)
            {
                disposed = true;
                stopping.Cancel();
                stopping.Dispose();
            }
        }

        // Raised on the writer's thread: only flag the request; the update runs on the thread pool.
        private void OnItemsChanged(object? sender, EventArgs e) => Request();

        private void Request()
        {
            lock (owner.gate)
            {
                if (disposed)
                {
                    return;
                }

                requested = true;
                if (Running is null)
                {
                    var token = stopping.Token;
                    Running = Task.Run(() => RunAsync(token), CancellationToken.None);
                }
            }
        }

        private async Task RunAsync(CancellationToken token)
        {
            while (true)
            {
                lock (owner.gate)
                {
                    if (!requested || disposed)
                    {
                        Running = null;
                        return;
                    }

                    requested = false;
                }

                try
                {
                    await owner.UpdateAsync(library, token).ConfigureAwait(false);
                }
                catch (Exception exception) when ((exception is OperationCanceledException && token.IsCancellationRequested) || exception is ObjectDisposedException)
                {
                    // The library closed or another one opened.
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // What wasn't written stays queued.
                    owner.LogFailed(exception);
                }
            }
        }
    }
}
