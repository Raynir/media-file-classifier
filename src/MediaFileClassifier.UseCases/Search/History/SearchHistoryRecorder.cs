using System.Runtime.CompilerServices;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Search.History.RecordSearch;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Search.History;

/// <summary>
/// Decides when a search counts as run, for the history (E09-S08-T01): once the user paused on its results for
/// <see cref="PauseDelay"/> with nothing changed, or opened one of them (<see cref="NoteItemOpened"/>). Typing restarts
/// the search on every pause of the search box, and so restarts the wait: a word typed letter by letter is one entry.
/// A search is recorded once while it stays; running it again after another one moves it to the top.
/// </summary>
public sealed partial class SearchHistoryRecorder : IDisposable
{
    /// <summary>
    /// How long the results must stay unchanged before the search counts.
    /// </summary>
    public static readonly TimeSpan PauseDelay = TimeSpan.FromSeconds(2);

    private readonly SearchResultSource source;
    private readonly ILibrarySession session;
    private readonly ISettingsStore? settings;
    private readonly ConditionalWeakTable<ReferenceImage, string> knownPictures = [];
    private readonly ISender sender;
    private readonly ILogger<SearchHistoryRecorder> logger;
    private readonly ITimer timer;
    private readonly Lock syncRoot = new();
    private ExecutedSearch? pending;
    private string? recordedKey;
    private string? shownFor;
    private (WeakReference<ReferenceImage> Image, string Hash)? lastImage;
    private bool isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchHistoryRecorder"/> class.
    /// </summary>
    /// <param name="source">The search results.</param>
    /// <param name="session">Holds the open library; a search is recorded in the library it ran in.</param>
    /// <param name="sender">Sends <see cref="RecordSearchCommand"/>.</param>
    /// <param name="clock">Times the pause.</param>
    /// <param name="logger">Logs a record that failed.</param>
    /// <param name="settings">Tells whether searches are remembered (<see cref="SearchHistorySettings.RememberRecent"/>); without it they always are.</param>
    public SearchHistoryRecorder(SearchResultSource source, ILibrarySession session, ISender sender, TimeProvider clock, ILogger<SearchHistoryRecorder> logger, ISettingsStore? settings = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        this.source = source;
        this.session = session;
        this.settings = settings;
        this.sender = sender;
        this.logger = logger;
        timer = clock.CreateTimer(_ => OnPaused(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        source.Changed += OnSearchChanged;
        source.SummaryChanged += OnResultsShown;
        session.CurrentChanged += OnLibraryChanged;
        if (settings is not null)
        {
            settings.Changed += OnSettingChanged;
        }
    }

    /// <summary>
    /// Forgets which search was recorded last, after the history was cleared or an entry removed, so the same search
    /// run again is recorded again.
    /// </summary>
    public void Forget()
    {
        lock (syncRoot)
        {
            recordedKey = null;
        }
    }

    /// <summary>
    /// Tells the recorder that a picture read back from the history is the picture of an entry, so searching with it
    /// again is that entry (and not a new one for the smaller stored copy).
    /// </summary>
    /// <param name="image">The picture.</param>
    /// <param name="matchKey">The entry's match key.</param>
    public void KnowPicture(ReferenceImage image, string matchKey)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentException.ThrowIfNullOrEmpty(matchKey);

        // The key ends with the hash of the original picture.
        knownPictures.AddOrUpdate(image, matchKey[(matchKey.LastIndexOf('\n') + 1)..]);
    }

    /// <summary>
    /// Records the search shown now, if it isn't yet, because the user opened one of its results.
    /// </summary>
    public void NoteItemOpened()
    {
        ExecutedSearch? search;
        lock (syncRoot)
        {
            search = Current();
            if (search is null || search.MatchKey == recordedKey)
            {
                return;
            }

            pending = null;
            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            recordedKey = search.MatchKey;
        }

        _ = RecordAsync(search);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (syncRoot)
        {
            isDisposed = true;
            pending = null;
        }

        source.Changed -= OnSearchChanged;
        source.SummaryChanged -= OnResultsShown;
        session.CurrentChanged -= OnLibraryChanged;
        if (settings is not null)
        {
            settings.Changed -= OnSettingChanged;
        }

        timer.Dispose();
    }

    private void OnSearchChanged(object? sender, EventArgs e)
    {
        lock (syncRoot)
        {
            var search = Current();
            if (search is null || search.MatchKey == recordedKey)
            {
                // Browsing, or back to the search just recorded: nothing waits.
                pending = null;
                timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                return;
            }

            // The same search refreshed (e.g. items imported) keeps its wait; another one starts it again.
            if (pending?.MatchKey != search.MatchKey)
            {
                shownFor = null;
                Wait(search);
            }
        }
    }

    private void OnResultsShown(object? sender, EventArgs e)
    {
        lock (syncRoot)
        {
            // The pause counts from when the results are shown, when they come after the search started.
            // Only the first time: refreshes of the same results (an import running) must not push the wait back.
            if (pending is not null && shownFor != pending.MatchKey && source.Summary is not null && Current()?.MatchKey == pending.MatchKey)
            {
                shownFor = pending.MatchKey;
                Wait(pending);
            }
        }
    }

    private void OnSettingChanged(object? sender, SettingChangedEventArgs e)
    {
        if (e.Setting.Key != SearchHistorySettings.RememberRecent.Key)
        {
            return;
        }

        // Turned off: nothing waits any more. Turned on: the search on screen counts again from its next change.
        lock (syncRoot)
        {
            pending = null;
            recordedKey = null;
            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnLibraryChanged(object? sender, EventArgs e)
    {
        lock (syncRoot)
        {
            // A search waiting belongs to the library that closed; in the next one any search counts again.
            pending = null;
            recordedKey = null;
            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnPaused()
    {
        ExecutedSearch? search;
        lock (syncRoot)
        {
            search = pending;
            pending = null;
            if (isDisposed || search is null || Current()?.MatchKey != search.MatchKey)
            {
                return;
            }

            recordedKey = search.MatchKey;
        }

        _ = RecordAsync(search);
    }

    private void Wait(ExecutedSearch search)
    {
        pending = search;
        timer.Change(PauseDelay, Timeout.InfiniteTimeSpan);
    }

    // With the history off there is no current search to record (D780).
    private ExecutedSearch? Current() => settings is not null && !settings.Get(SearchHistorySettings.RememberRecent)
        ? null
        : SearchHistoryKeys.Describe(source.Text, source.Filters, source.SimilarTo, source.ReferenceImage, HashImage);

    // A picture's bytes are hashed once, not on every change of the results.
    private string HashImage(ReferenceImage image)
    {
        if (knownPictures.TryGetValue(image, out var known))
        {
            return known;
        }

        if (lastImage is { } last && last.Image.TryGetTarget(out var cached) && ReferenceEquals(cached, image))
        {
            return last.Hash;
        }

        var hash = SearchHistoryKeys.HashImage(image);
        lastImage = (new WeakReference<ReferenceImage>(image), hash);
        return hash;
    }

    private async Task RecordAsync(ExecutedSearch search)
    {
        try
        {
            await sender.Send(new RecordSearchCommand(search)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The history is a convenience: a failure mustn't reach the search.
            LogRecordFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recording a search in the history failed")]
    private partial void LogRecordFailed(Exception exception);
}
