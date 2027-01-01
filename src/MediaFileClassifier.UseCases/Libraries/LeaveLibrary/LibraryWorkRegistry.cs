using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.UseCases.Libraries.LeaveLibrary;

/// <summary>
/// Work on the open library that isn't a job, so it can't continue once the library closes (E02-S08-T02): each piece
/// registers itself while it runs. An undo also registers, so that closing waits for it. The jobs that can't continue,
/// the metadata export, are found in the library.
/// </summary>
public sealed class LibraryWorkRegistry
{
    private readonly Lock gate = new();
    private readonly List<LibraryWork> running = [];
    private IOpenLibrary? closing;
    private readonly List<TaskCompletionSource> reopening = [];
    private bool quitting;
    private int held;

    /// <summary>
    /// Counts work as running until the result is disposed, for work that closing or switching the library doesn't stop
    /// or ask about, such as the resolution of duplicates.
    /// </summary>
    /// <returns>Ends the work's count when disposed.</returns>
    public IDisposable Hold()
    {
        lock (gate)
        {
            held++;
        }

        return new Held(this);
    }

    /// <summary>
    /// Gets a value indicating whether anything runs that quitting would cut off. The app's own clean-up doesn't count.
    /// </summary>
    public bool HasRunningWork
    {
        get
        {
            lock (gate)
            {
                return held > 0 || reopening.Count > 0 || running.Any(work => work.Kind != LibraryWorkKind.CleanUp);
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether an undo is running on any library.
    /// </summary>
    public bool HasRunningUndo
    {
        get
        {
            lock (gate)
            {
                return reopening.Count > 0 || running.Any(work => work.Kind == LibraryWorkKind.Undo);
            }
        }
    }

    /// <summary>
    /// Gets whether quitting has begun to wait for the undos: from then on, none starts anymore.
    /// </summary>
    public bool IsQuitting
    {
        get
        {
            lock (gate)
            {
                return quitting;
            }
        }
    }

    /// <summary>
    /// Gets how many undos that reopen their library have registered so far, the ended ones too. A caller that noted it
    /// before starting one can tell "not registered yet" from "already ended" (MFC-1241).
    /// </summary>
    public int ReopeningUndosBegun
    {
        get
        {
            lock (gate)
            {
                return field;
            }
        }

        private set;
    }

    /// <summary>
    /// Registers work that starts now. Dispose the result when the work has ended, also when it was stopped.
    /// </summary>
    /// <param name="library">The library it works on.</param>
    /// <param name="kind">What it is.</param>
    /// <param name="cancellationToken">The caller's own token, which stops the work too.</param>
    /// <returns>The work, with the token it must run with. The token is already cancelled when the library is closing.</returns>
    public LibraryWork Begin(IOpenLibrary library, LibraryWorkKind kind, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);

        var work = new LibraryWork(this, library, kind, cancellationToken);
        bool isClosing;
        lock (gate)
        {
            running.Add(work);
            isClosing = quitting || ReferenceEquals(closing, library);
        }

        if (isClosing)
        {
            work.Cancel();
        }

        return work;
    }

    /// <summary>
    /// Gets the kinds of work running on a library that leaving it would lose, each once: an undo, which is waited for,
    /// isn't among them.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <returns>The kinds, in their display order.</returns>
    public IReadOnlyList<LibraryWorkKind> GetRunning(IOpenLibrary library)
    {
        lock (gate)
        {
            return [.. running.Where(work => ReferenceEquals(work.Library, library) && work.Kind is not (LibraryWorkKind.Undo or LibraryWorkKind.CleanUp)).Select(work => work.Kind).Distinct().Order()];
        }
    }

    /// <summary>
    /// Stops the work on a library that is about to close, and waits until it has ended. New work on it is stopped at
    /// once until the result is disposed.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <returns>Dispose it when the library is closed.</returns>
    public async Task<IDisposable> StopAsync(IOpenLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);

        LibraryWork[] stopping;
        lock (gate)
        {
            closing = library;
            stopping = [.. running.Where(work => ReferenceEquals(work.Library, library))];
        }

        foreach (var work in stopping)
        {
            work.Cancel();
        }

        await Task.WhenAll(stopping.Select(work => work.Ended)).ConfigureAwait(false);
        return new Closing(this, library);
    }

    /// <summary>
    /// Registers an undo that closes and reopens its library itself, such as undoing a metadata import. It isn't work on
    /// one library: <see cref="StopAsync"/> neither cancels nor waits for it, which would make it wait for its own close.
    /// Only quitting waits for it.
    /// </summary>
    /// <returns>Dispose it when the undo has ended; <see langword="null"/> while the app is quitting, when it mustn't start.</returns>
    public IDisposable? TryBeginReopeningUndo()
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (quitting)
            {
                return null;
            }

            reopening.Add(ended);
            ReopeningUndosBegun++;
        }

        return new ReopeningUndo(this, ended);
    }

    /// <summary>
    /// For quitting: waits for the undos that are running, on any library, without cancelling them. All work that starts
    /// from now on is stopped at once, so nothing new begins while the app closes (MFC-1214).
    /// </summary>
    /// <returns>A task that completes when those undos have ended.</returns>
    public Task FinishUndosAsync()
    {
        lock (gate)
        {
            quitting = true;
            return Task.WhenAll([.. running.Where(work => work.Kind == LibraryWorkKind.Undo).Select(work => work.Ended), .. reopening.Select(undo => undo.Task)]);
        }
    }

    /// <summary>
    /// For quitting, after <see cref="FinishUndosAsync"/>: stops the merges of an import's confirmed matches and waits
    /// until what they merged is stored and queued for embedding (MFC-1202). That takes a moment, not the whole merge.
    /// </summary>
    /// <returns>A task that completes when they have ended.</returns>
    public Task StopImportMergesAsync()
    {
        LibraryWork[] stopping;
        lock (gate)
        {
            stopping = [.. running.Where(work => work.Kind == LibraryWorkKind.ImportMerge)];
        }

        foreach (var work in stopping)
        {
            work.Cancel();
        }

        return Task.WhenAll(stopping.Select(work => work.Ended));
    }

    internal void Remove(LibraryWork work)
    {
        lock (gate)
        {
            running.Remove(work);
        }
    }

    private sealed class ReopeningUndo(LibraryWorkRegistry owner, TaskCompletionSource ended) : IDisposable
    {
        public void Dispose()
        {
            lock (owner.gate)
            {
                owner.reopening.Remove(ended);
            }

            ended.TrySetResult();
        }
    }

    private sealed class Held(LibraryWorkRegistry owner) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            lock (owner.gate)
            {
                owner.held -= disposed ? 0 : 1;
                disposed = true;
            }
        }
    }

    private sealed class Closing(LibraryWorkRegistry owner, IOpenLibrary library) : IDisposable
    {
        public void Dispose()
        {
            lock (owner.gate)
            {
                if (ReferenceEquals(owner.closing, library))
                {
                    owner.closing = null;
                }
            }
        }
    }
}
