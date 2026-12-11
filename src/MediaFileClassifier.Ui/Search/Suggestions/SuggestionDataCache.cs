using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Search.Suggestions;
using MediaFileClassifier.UseCases.Search.Suggestions.LoadSuggestionData;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Search.Suggestions;

/// <summary>
/// Keeps the open library's <see cref="SuggestionData"/> in memory for the search suggestions (E09-S07-T01), so the popup
/// matches each keystroke without a query. It loads when a library opens, and again <see cref="ReloadDelay"/> after
/// the last change to the items, their tags and values, the collections or the folders: a burst of changes (indexing,
/// tagging a selection) loads once. Until a load ends the previous data stays, so a suggestion's count can lag a few
/// seconds behind a change. A load that fails is logged and the previous data kept.
/// </summary>
public sealed partial class SuggestionDataCache : IDisposable
{
    /// <summary>
    /// The wait after the last change before the data loads again, as for the saved search counts (D817).
    /// </summary>
    public static readonly TimeSpan ReloadDelay = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The longest a reload is put off by changes that keep coming (a long import), so the suggestions don't go stale.
    /// </summary>
    public static readonly TimeSpan MaxReloadWait = TimeSpan.FromSeconds(30);

    private readonly ISender sender;
    private readonly ILibrarySession session;
    private readonly TimeProvider clock;
    private readonly Action<Action> post;
    private readonly ILogger<SuggestionDataCache> logger;
    private IOpenLibrary? watched;
    private UiTimer? reloadTimer;
    private DateTimeOffset waitingSince;
    private CancellationTokenSource? loading;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SuggestionDataCache"/> class and starts loading the open library's data.
    /// </summary>
    /// <param name="sender">Sends <see cref="LoadSuggestionDataQuery"/>.</param>
    /// <param name="session">Holds the open library.</param>
    /// <param name="clock">Times the wait after a change.</param>
    /// <param name="post">Runs an action on the UI thread, or <see langword="null"/> for the Avalonia dispatcher.</param>
    /// <param name="logger">Logs a load that failed.</param>
    public SuggestionDataCache(ISender sender, ILibrarySession session, TimeProvider? clock = null, Action<Action>? post = null, ILogger<SuggestionDataCache>? logger = null)
    {
        this.sender = sender;
        this.session = session;
        this.clock = clock ?? TimeProvider.System;
        this.post = post ?? (action => Dispatcher.UIThread.Post(action));
        this.logger = logger ?? NullLogger<SuggestionDataCache>.Instance;
        session.CurrentChanged += OnLibraryChangedEvent;
        Watch();
        Load();
    }

    /// <summary>
    /// Gets the data loaded last; <see cref="SuggestionData.Empty"/> before the first load ends or with no library.
    /// </summary>
    public SuggestionData Data { get; private set; } = SuggestionData.Empty;

    /// <summary>
    /// Gets the load under way, or the last one; for tests and the real-app check.
    /// </summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        session.CurrentChanged -= OnLibraryChangedEvent;
        Unwatch();
        reloadTimer?.Dispose();
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The search suggestions couldn't be loaded; the previous ones stay")]
    private partial void LogLoadFailed(Exception exception);

    private void OnLibraryChangedEvent(object? sender, EventArgs e) => post(() =>
    {
        if (disposed)
        {
            return;
        }

        // Another library's tags mean nothing here: drop them at once rather than after the load.
        Data = SuggestionData.Empty;
        reloadTimer?.Stop();
        Watch();
        Load();
    });

    private void OnContentChangedEvent(object? sender, EventArgs e) => post(ScheduleReload);

    private void ScheduleReload()
    {
        if (disposed)
        {
            return;
        }

        if (reloadTimer is null)
        {
            reloadTimer = new UiTimer(clock, ReloadDelay);
            reloadTimer.Tick += (_, _) =>
            {
                reloadTimer.Stop();
                Load();
            };
        }

        // Each change starts the wait again: the data loads once the changes stop, or after MaxReloadWait of changes.
        var now = clock.GetUtcNow();
        if (reloadTimer.IsEnabled)
        {
            if (now - waitingSince >= MaxReloadWait - ReloadDelay)
            {
                return;
            }
        }
        else
        {
            waitingSince = now;
        }

        reloadTimer.Stop();
        reloadTimer.Start();
    }

    private void Load()
    {
        if (disposed)
        {
            return;
        }

        // A load still under way would bring older data; the newer one replaces it.
        loading?.Cancel();
        loading?.Dispose();
        var run = new CancellationTokenSource();
        loading = run;
        var library = session.Current;
        Loading = LoadAsync(library, run.Token);
    }

    private async Task LoadAsync(IOpenLibrary? library, CancellationToken cancellationToken)
    {
        try
        {
            var data = library is null
                ? SuggestionData.Empty
                : await Task.Run(() => sender.Send(new LoadSuggestionDataQuery(), cancellationToken), cancellationToken).ConfigureAwait(false);
            var done = new TaskCompletionSource();
            post(() =>
            {
                // A newer load or another library makes this one stale.
                if (!disposed && !cancellationToken.IsCancellationRequested && ReferenceEquals(library, session.Current))
                {
                    Data = data;
                }

                done.TrySetResult();
            });
            await done.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Replaced by a newer load.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogLoadFailed(ex);
        }
    }

    // A stub library in a test container may have no repositories; there is nothing to watch then.
    private void Watch()
    {
        Unwatch();
        watched = session.Current;
        if (watched is not null)
        {
            watched.Items?.Changed += OnContentChangedEvent;
            watched.Metadata?.Changed += OnContentChangedEvent;
            watched.Collections?.Changed += OnContentChangedEvent;
            watched.Folders?.Changed += OnContentChangedEvent;
        }
    }

    private void Unwatch()
    {
        if (watched is not null)
        {
            watched.Items?.Changed -= OnContentChangedEvent;
            watched.Metadata?.Changed -= OnContentChangedEvent;
            watched.Collections?.Changed -= OnContentChangedEvent;
            watched.Folders?.Changed -= OnContentChangedEvent;
            watched = null;
        }
    }
}
