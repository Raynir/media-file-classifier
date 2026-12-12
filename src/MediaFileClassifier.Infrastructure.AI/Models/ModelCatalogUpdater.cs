using System.Net;
using System.Text;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.AI.Models;

/// <summary>
/// Fetches the published model catalogue in the background after startup and caches it, so a changed URL is picked up
/// on the next start (E19-S03-T01). <see cref="ModelCatalog"/> reads the cache once at startup.
/// </summary>
/// <remarks>
/// Offline, or when the fetch fails, nothing happens beyond a log line: the cached or embedded catalogue stays in use.
/// Only a file that reads as a published catalogue replaces the cache, and the cache is replaced atomically.
/// </remarks>
public sealed partial class ModelCatalogUpdater : IDisposable
{
    private readonly HttpClient httpClient;
    private readonly Uri url;
    private readonly string cachePath;
    private readonly ILogger logger;
    private readonly CancellationTokenSource stopping = new();
    private int started;

    /// <summary>
    /// Initializes a new instance of the <see cref="ModelCatalogUpdater"/> class.
    /// </summary>
    /// <param name="appPaths">Where the app keeps its cache.</param>
    /// <param name="logger">Logger.</param>
    public ModelCatalogUpdater(IAppPaths appPaths, ILogger<ModelCatalogUpdater> logger)
        : this(appPaths, new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }, PublishedModelCatalog.Url, TimeSpan.FromSeconds(30), logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ModelCatalogUpdater"/> class with a given HTTP handler.
    /// </summary>
    /// <param name="appPaths">Where the app keeps its cache.</param>
    /// <param name="handler">The HTTP handler.</param>
    /// <param name="url">Where the published catalogue is.</param>
    /// <param name="timeout">How long the fetch may take.</param>
    /// <param name="logger">Logger.</param>
    internal ModelCatalogUpdater(IAppPaths appPaths, HttpMessageHandler handler, Uri url, TimeSpan timeout, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(appPaths);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(url);

        httpClient = new HttpClient(handler, disposeHandler: true) { Timeout = timeout, MaxResponseContentBufferSize = PublishedModelCatalog.MaxSize };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("MediaFileClassifier");
        this.url = url;
        cachePath = Path.Combine(appPaths.CacheDirectory, PublishedModelCatalog.CacheFileName);
        this.logger = logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// Gets the background refresh <see cref="Start"/> began, for tests.
    /// </summary>
    internal Task Refreshing { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Starts the background refresh, once.
    /// </summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 0)
        {
            Refreshing = Task.Run(() => RefreshAsync(stopping.Token));
        }
    }

    /// <summary>
    /// Fetches the published catalogue and caches it if it reads as one. Never throws, except when cancelled.
    /// </summary>
    /// <param name="cancellationToken">Cancels the fetch.</param>
    /// <returns><c>true</c> if the cache now holds the published catalogue.</returns>
    internal async Task<bool> RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LogFetchFailed(logger, url, $"the server answered {(int)response.StatusCode}");
                return false;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!PublishedModelCatalog.TryParse(json, out var published))
            {
                LogFetchFailed(logger, url, "it isn't a model catalogue");
                return false;
            }

            if (File.Exists(cachePath) && await File.ReadAllTextAsync(cachePath, cancellationToken).ConfigureAwait(false) == json)
            {
                return true;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var temporary = cachePath + ".tmp";
            await File.WriteAllTextAsync(temporary, json, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(temporary, cachePath, overwrite: true);
            LogCached(logger, published.Revision);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Offline, timed out, an unreadable answer (e.g. an unknown charset from a proxy), or the cache can't be
            // written: the catalogue in use stays.
            LogFetchFailed(logger, url, ex.Message);
            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        stopping.Cancel();
        try
        {
            Refreshing.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // Cancelled.
        }

        httpClient.Dispose();
        stopping.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Published model catalogue revision {Revision} cached; it applies from the next start")]
    private static partial void LogCached(ILogger logger, int revision);

    [LoggerMessage(Level = LogLevel.Information, Message = "The published model catalogue couldn't be fetched from {Url}: {Problem}")]
    private static partial void LogFetchFailed(ILogger logger, Uri url, string problem);
}
