using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Maintenance.RedoPictures;
using MediaFileClassifier.UseCases.Maintenance.RedoVideos;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Maintenance;

/// <summary>
/// Starts <see cref="RedoVideosCommand"/> and <see cref="RedoPicturesCommand"/> by itself (MFC-1157, E03-S08): when a
/// library has opened and when a decoder turns available while one is open. A command does nothing when there is nothing to redo, so this is cheap and repeats
/// safely. Start it once at start-up.
/// </summary>
public sealed partial class RedoOnDecoderAvailable : IDisposable
{
    private readonly ILibrarySession session;
    private readonly ICapabilityService capabilities;
    private readonly ISender sender;
    private readonly ILogger<RedoOnDecoderAvailable> logger;
    private bool started;

    /// <summary>
    /// Initializes a new instance of the <see cref="RedoOnDecoderAvailable"/> class.
    /// </summary>
    /// <param name="session">The open library.</param>
    /// <param name="capabilities">The capabilities.</param>
    /// <param name="sender">Sends the command.</param>
    /// <param name="logger">Logger.</param>
    public RedoOnDecoderAvailable(ILibrarySession session, ICapabilityService capabilities, ISender sender, ILogger<RedoOnDecoderAvailable> logger)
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
                await sender.Send(new RedoPicturesCommand()).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't queue the redo of the files imported without their decoder")]
    private partial void LogFailed(Exception exception);
}
