using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Maintenance.RedoVideos;

/// <summary>
/// Starts <see cref="RedoVideosCommand"/> by itself (MFC-1157): when a library has opened and when FFmpeg turns
/// available while one is open. The command does nothing when there is nothing to redo, so this is cheap and repeats
/// safely. Start it once at start-up.
/// </summary>
public sealed partial class RedoVideosOnFfmpegAvailable : IDisposable
{
    private readonly ILibrarySession session;
    private readonly ICapabilityService capabilities;
    private readonly ISender sender;
    private readonly ILogger<RedoVideosOnFfmpegAvailable> logger;
    private bool started;

    /// <summary>
    /// Initializes a new instance of the <see cref="RedoVideosOnFfmpegAvailable"/> class.
    /// </summary>
    /// <param name="session">The open library.</param>
    /// <param name="capabilities">The capabilities.</param>
    /// <param name="sender">Sends the command.</param>
    /// <param name="logger">Logger.</param>
    public RedoVideosOnFfmpegAvailable(ILibrarySession session, ICapabilityService capabilities, ISender sender, ILogger<RedoVideosOnFfmpegAvailable> logger)
    {
        this.session = session;
        this.capabilities = capabilities;
        this.sender = sender;
        this.logger = logger;
    }

    /// <summary>
    /// Starts listening, and checks the library that is open already.
    /// </summary>
    public void Start()
    {
        if (started)
        {
            return;
        }

        started = true;
        session.CurrentChanged += OnChanged;
        capabilities.FlagChanged += OnChanged;
        OnChanged(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        session.CurrentChanged -= OnChanged;
        capabilities.FlagChanged -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => _ = RunAsync();

    private async Task RunAsync()
    {
        try
        {
            if (session.Current is not null)
            {
                await sender.Send(new RedoVideosCommand()).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't queue the redo of the videos imported without FFmpeg")]
    private partial void LogFailed(Exception exception);
}
