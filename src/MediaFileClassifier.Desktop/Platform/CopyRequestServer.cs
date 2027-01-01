using System.IO.Pipes;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Ui.Shell.Tray;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Listens for requests of other processes of the app with the same data folder (<see cref="RunningCopies"/>) and
/// passes them to their <see cref="ICopyRequestHandler"/> on the UI thread.
/// </summary>
/// <param name="paths">The app's folders.</param>
/// <param name="handlers">Answer the requests.</param>
/// <param name="logger">Logger.</param>
internal sealed partial class CopyRequestServer(IAppPaths paths, IEnumerable<ICopyRequestHandler> handlers, ILogger<CopyRequestServer> logger) : IDisposable
{
    // A sender that connects and says nothing doesn't hold its pipe for long.
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, ICopyRequestHandler> handlers = handlers.ToDictionary(handler => handler.Name, StringComparer.Ordinal);
    private readonly CancellationTokenSource stopping = new();
    private TimeProvider clock = TimeProvider.System;

    /// <summary>
    /// Listens from the app's start to its exit.
    /// </summary>
    /// <param name="lifetime">The app's lifetime.</param>
    public void Attach(IClassicDesktopStyleApplicationLifetime lifetime)
    {
        lifetime.Startup += (_, _) =>
        {
            var dispatcher = Dispatcher.UIThread;
            Start(RunningCopies.PipeName(paths.DataDirectory, Environment.ProcessId), work => dispatcher.InvokeAsync(work).GetTask());
        };
        lifetime.Exit += (_, _) => stopping.Cancel();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        stopping.Cancel();
        stopping.Dispose();
    }

    /// <summary>
    /// Starts listening. The pipe exists when this returns.
    /// </summary>
    /// <param name="pipeName">The pipe.</param>
    /// <param name="onUiThread">Runs work on the UI thread.</param>
    /// <param name="clock">The clock a request's time runs on, or <see langword="null"/> for the system's.</param>
    internal void Start(string pipeName, Func<Func<string?>, Task<string?>> onUiThread, TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        try
        {
            _ = ListenAsync(pipeName, Create(pipeName), onUiThread, stopping.Token);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogNotListening(exception);
        }
    }

    private static NamedPipeServerStream Create(string pipeName) => new(
        pipeName,
        PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task ListenAsync(string pipeName, NamedPipeServerStream pipe, Func<Func<string?>, Task<string?>> onUiThread, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                try
                {
                    await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // The sender hung up before it was heard.
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    pipe = Create(pipeName);
                    continue;
                }

                // The next pipe first, so there is always one to find.
                var connected = pipe;
                pipe = Create(pipeName);
                _ = AnswerAsync(connected, onUiThread, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // The app exits.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogNotListening(exception);
        }
        finally
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task AnswerAsync(NamedPipeServerStream pipe, Func<Func<string?>, Task<string?>> onUiThread, CancellationToken cancellationToken)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                using var time = new CancellationTokenSource(RequestTimeout, clock);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, time.Token);
                var request = await CopyMessage.ReadAsync(pipe, timeout.Token).ConfigureAwait(false);
                if (request.Count == 0)
                {
                    return;
                }

                // A request of a newer version is unknown here; its sender goes on alone. So does one that waited too long
                // for a busy UI thread: showing the window then would open a second one.
                var answer = handlers.TryGetValue(request[0], out var handler)
                    ? await onUiThread(() => timeout.IsCancellationRequested ? null : handler.Handle(request.Count > 1 ? request[1] : null)).ConfigureAwait(false)
                    : null;
                await CopyMessage.WriteAsync(pipe, answer is null ? [] : [answer], cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException)
            {
                // The sender gave up, or the app exits.
            }
#pragma warning disable CA1031 // A handler that fails must not end the app for another process.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogFailed(exception);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The app can't hear a second start")]
    private partial void LogNotListening(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A request of another copy of the app failed")]
    private partial void LogFailed(Exception exception);
}
