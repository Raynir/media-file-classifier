using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// Loads one dashboard element while the page is visible: at once when it starts, then when something asks for it, but
/// never more often than the element allows. Use it on the UI thread.
/// </summary>
internal sealed partial class DashboardRefresher : IDisposable
{
    private readonly DashboardElement element;
    private readonly TimeProvider clock;
    private readonly ILogger logger;
    private readonly Action loaded;
    private readonly UiTimer timer;
    private CancellationTokenSource? loading;
    private IDisposable? following;
    private long startedAt;
    private bool isStarted;
    private bool isAskedAgain;

    /// <summary>
    /// Initializes a new instance of the <see cref="DashboardRefresher"/> class.
    /// </summary>
    /// <param name="element">What it loads.</param>
    /// <param name="clock">Times the loads.</param>
    /// <param name="logger">Logs figures that couldn't be read.</param>
    /// <param name="loaded">Runs after each load, also a failed one.</param>
    public DashboardRefresher(DashboardElement element, TimeProvider clock, ILogger logger, Action loaded)
    {
        this.element = element;
        this.clock = clock;
        this.logger = logger;
        this.loaded = loaded;
        timer = new UiTimer(clock, element.MinInterval);
        timer.Tick += (_, _) => _ = LoadAsync();
        element.Retry = () =>
        {
            if (isStarted && loading is null)
            {
                _ = LoadAsync();
            }
        };
    }

    /// <summary>
    /// Gets the element.
    /// </summary>
    public DashboardElement Element => element;

    /// <summary>
    /// Follows the element's sources and loads it now.
    /// </summary>
    /// <returns>A task that completes when the first load ended.</returns>
    public Task StartAsync()
    {
        if (isStarted)
        {
            return Task.CompletedTask;
        }

        isStarted = true;
        following = element.Follow?.Invoke(() => UiDispatch.Post(Request));
        return LoadAsync();
    }

    /// <summary>
    /// Stops following and loading. What was loaded stays.
    /// </summary>
    public void Stop()
    {
        isStarted = false;
        isAskedAgain = false;
        timer.Stop();
        following?.Dispose();
        following = null;
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
    }

    /// <summary>
    /// Asks for a load. It runs as soon as the shortest time between two loads allows.
    /// </summary>
    public void Request()
    {
        if (!isStarted)
        {
            return;
        }

        if (loading is not null)
        {
            isAskedAgain = true;
            return;
        }

        // The timer may be running for a later, regular load.
        timer.Stop();
        var wait = element.MinInterval - clock.GetElapsedTime(startedAt);
        if (wait <= TimeSpan.Zero)
        {
            _ = LoadAsync();
        }
        else
        {
            StartTimer(wait);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Stop();
        timer.Dispose();
    }

    private async Task LoadAsync()
    {
        timer.Stop();
        isAskedAgain = false;
        startedAt = clock.GetTimestamp();
        var source = new CancellationTokenSource();
        loading = source;
        try
        {
            var show = await element.LoadAsync(source.Token);
            if (!ReferenceEquals(loading, source))
            {
                return;
            }

            show();
            element.Succeed();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Left meanwhile, or the library closed under the query: nobody waits for the figures.
            if (!ReferenceEquals(loading, source))
            {
                return;
            }

            // Once, not at each refresh while it stays broken.
            if (!element.HasFailed)
            {
                LogFailed(exception, element.Id);
            }

            element.Fail();
        }

        source.Dispose();
        loading = null;
        loaded();
        if (!isStarted || loading is not null)
        {
            return;
        }

        if (isAskedAgain)
        {
            Request();
        }
        else if (element.Every is { } every)
        {
            StartTimer(every);
        }
    }

    private void StartTimer(TimeSpan due)
    {
        timer.Interval = due;
        timer.Start();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The dashboard couldn't read {Element}.")]
    private partial void LogFailed(Exception exception, string element);
}
