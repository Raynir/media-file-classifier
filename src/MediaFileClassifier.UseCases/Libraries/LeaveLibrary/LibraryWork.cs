using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.UseCases.Libraries.LeaveLibrary;

/// <summary>
/// A running piece of work on a library, from <see cref="LibraryWorkRegistry.Begin"/>. It is lost when the library
/// closes, except an undo, which the close waits for.
/// </summary>
public sealed class LibraryWork : IDisposable
{
    private readonly LibraryWorkRegistry owner;
    private readonly CancellationTokenSource stop;
    private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock gate = new();
    private bool disposed;

    internal LibraryWork(LibraryWorkRegistry owner, IOpenLibrary library, LibraryWorkKind kind, CancellationToken cancellationToken)
    {
        this.owner = owner;
        Library = library;
        Kind = kind;
        stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Token = stop.Token;
    }

    /// <summary>
    /// Gets what the work is.
    /// </summary>
    public LibraryWorkKind Kind { get; }

    /// <summary>
    /// Gets the token the work runs with: cancelled when the library is about to close.
    /// </summary>
    public CancellationToken Token { get; }

    internal IOpenLibrary Library { get; }

    internal Task Ended => ended.Task;

    /// <summary>
    /// Says that the work has ended and no longer uses the library.
    /// </summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
        }

        owner.Remove(this);
        stop.Dispose();
        ended.TrySetResult();
    }

    // Asynchronous, so what the work does on cancellation can't run in here, under the lock.
    internal void Cancel()
    {
        lock (gate)
        {
            if (!disposed)
            {
                _ = stop.CancelAsync();
            }
        }
    }
}
