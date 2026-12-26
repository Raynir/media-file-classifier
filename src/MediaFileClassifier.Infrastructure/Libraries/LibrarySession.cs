using System.Diagnostics.CodeAnalysis;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Libraries;

/// <summary>
/// Keeps the open library and closes it when another one replaces it. Background processing (E05) follows the open
/// library: it stops before a library closes, and starts, resuming interrupted work, when one opens.
/// </summary>
/// <param name="jobs">The job system, or <c>null</c> where nothing is processed in the background.</param>
/// <param name="logger">Logger, or <c>null</c> to log nothing.</param>
public sealed partial class LibrarySession(IJobSystem? jobs = null, ILogger<LibrarySession>? logger = null) : ILibrarySession, IAsyncDisposable
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "It has no wait handle, and a late switch at shutdown must not find it disposed.")]
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ILogger logger = logger ?? NullLogger<LibrarySession>.Instance;

    /// <inheritdoc />
    public event EventHandler? CurrentChanged;

    /// <inheritdoc />
    public IOpenLibrary? Current { get; private set; }

    /// <inheritdoc />
    public async Task SetCurrentAsync(IOpenLibrary? library)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var previous = Current;
            if (ReferenceEquals(previous, library))
            {
                return;
            }

            Current = library;
            if (previous is not null)
            {
                await CloseAsync(previous).ConfigureAwait(false);
            }

            if (library is not null && jobs is not null)
            {
                await jobs.StartAsync(library).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }

        RaiseCurrentChanged();
    }

    /// <summary>
    /// Closes the open library when the app shuts down.
    /// </summary>
    /// <returns>A task that completes when the library is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Current is { } library)
            {
                Current = null;
                await CloseAsync(library).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    // Nothing may write to a library once it's closed, so its jobs stop first. A failure here is logged and doesn't
    // stop a switch halfway: the next library is open already, and this one's interrupted work resumes later.
    private async Task CloseAsync(IOpenLibrary library)
    {
        try
        {
            if (jobs is not null)
            {
                await jobs.StopAsync().ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            LogStopFailed(exception, library.Layout.RootDirectory);
        }

        try
        {
            await library.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogCloseFailed(exception, library.Layout.RootDirectory);
        }
    }

    // One subscriber that fails doesn't keep the others on the closed library.
    private void RaiseCurrentChanged()
    {
        foreach (var handler in CurrentChanged?.GetInvocationList() ?? [])
        {
            try
            {
                ((EventHandler)handler)(this, EventArgs.Empty);
            }
            catch (Exception exception)
            {
                LogSubscriberFailed(exception);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The jobs of {Library} couldn't be stopped before it closed")]
    private partial void LogStopFailed(Exception exception, string library);

    [LoggerMessage(Level = LogLevel.Error, Message = "The library {Library} didn't close cleanly")]
    private partial void LogCloseFailed(Exception exception, string library);

    [LoggerMessage(Level = LogLevel.Error, Message = "A part of the app couldn't follow the change of the open library")]
    private partial void LogSubscriberFailed(Exception exception);
}
