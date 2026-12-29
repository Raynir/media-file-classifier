using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.History;
using MediaFileClassifier.UseCases.Search.History.ClearRecentSearches;
using MediaFileClassifier.UseCases.Search.History.GetRecentSearches;
using MediaFileClassifier.UseCases.Search.History.LoadRecentSearchImage;
using MediaFileClassifier.UseCases.Search.History.RemoveRecentSearch;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Search.History;

/// <summary>
/// The Recent section of the search popup (E09-S08-T02, D777, D778): the searches of the open library, newest first. It
/// shows up to <see cref="EmptyLimit"/> rows under an empty box and up to <see cref="TypingLimit"/> whose text has a
/// word starting with what is typed. Choosing one puts its text, filters and mode back and searches at once. The rows
/// come from a copy of the history kept in memory (the popup answers on every keystroke), reloaded when the library or
/// its history changes.
/// </summary>
public sealed class RecentSearchesSection : ISearchPopupSection, IDisposable
{
    /// <summary>
    /// The most rows under an empty box.
    /// </summary>
    public const int EmptyLimit = 8;

    /// <summary>
    /// The most rows while typing.
    /// </summary>
    public const int TypingLimit = 3;

    private const int MostFilters = 3;

    private readonly ISender sender;
    private readonly SearchResultSource source;
    private readonly ILibrarySession session;
    private readonly ISettingsStore settings;
    private readonly Localizer localizer;
    private readonly FilterBarViewModel? filters;
    private readonly TimeProvider clock;
    private readonly Action<Action> post;
    private readonly ILogger logger;
    private readonly FilterRegistry? registry;
    private IReadOnlyList<RecentSearch> recent = [];
    private IOpenLibrary? watched;
    private int loadVersion;
    private bool asking;
    private bool isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecentSearchesSection"/> class.
    /// </summary>
    /// <param name="sender">Reads, removes and clears the history.</param>
    /// <param name="source">The search a chosen row is run on.</param>
    /// <param name="session">Holds the open library, whose history the rows come from.</param>
    /// <param name="settings">Tells whether searches are remembered.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="filters">Describes the filters of a row, or <see langword="null"/> to show none.</param>
    /// <param name="clock">Gives the time, for "2 h ago".</param>
    /// <param name="post">Runs an action on the UI thread, or <see langword="null"/> for the Avalonia dispatcher.</param>
    /// <param name="logger">Logs a history that couldn't be read.</param>
    /// <param name="registry">Tells when the custom fields change, which can take a filter from a row.</param>
    public RecentSearchesSection(
        ISender sender,
        SearchResultSource source,
        ILibrarySession session,
        ISettingsStore settings,
        Localizer localizer,
        FilterBarViewModel? filters = null,
        TimeProvider? clock = null,
        Action<Action>? post = null,
        ILogger<RecentSearchesSection>? logger = null,
        FilterRegistry? registry = null)
    {
        this.sender = sender;
        this.source = source;
        this.session = session;
        this.settings = settings;
        this.localizer = localizer;
        this.filters = filters;
        this.clock = clock ?? TimeProvider.System;
        this.post = post ?? (action => Dispatcher.UIThread.Post(action));
        this.logger = logger ?? NullLogger<RecentSearchesSection>.Instance;
        this.registry = registry;
        session.CurrentChanged += OnLibraryChanged;
        if (registry is not null)
        {
            registry.CustomFieldsChanged += OnCustomFieldsChanged;
        }

        Watch();
        Loading = LoadAsync();
    }

    /// <inheritdoc />
    public int Order => SearchPopupOrder.Recent;

    /// <inheritdoc />
    public string Header => localizer.Get(asking ? "SearchHistory_ClearPrompt" : "SearchHistory_Header");

    /// <inheritdoc />
    public SearchPopupMode Modes => SearchPopupMode.Any;

    /// <inheritdoc />
    public string? HeaderAction => asking || recent.Count == 0 ? null : localizer.Get("SearchHistory_ClearAll");

    /// <summary>
    /// Gets the task of the last load of the history, for tests.
    /// </summary>
    internal Task Loading { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<SearchPopupRow> GetRows(SearchPopupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!settings.Get(SearchHistorySettings.RememberRecent))
        {
            return [];
        }

        if (asking)
        {
            return
            [
                // Cancel first: the first Down lands on it, so Enter never wipes the history by accident.
                new SearchPopupRow { Text = localizer.Get("SearchHistory_Cancel"), Payload = Answer.Cancel },
                new SearchPopupRow { Text = localizer.Get("SearchHistory_Clear"), Payload = Answer.Clear },
            ];
        }

        var wanted = context.Text.Trim();
        var matches = wanted.Length == 0
            ? recent.Take(EmptyLimit)
            : recent.Where(search => HasWordStartingWith(search, wanted)).Take(TypingLimit);
        var now = clock.GetLocalNow();
        return [.. matches.Select(search => ToRow(search, now))];
    }

    /// <inheritdoc />
    public SearchPopupAfter Activate(SearchPopupRow row, SearchPopupContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(context);
        switch (row.Payload)
        {
            case Answer.Clear:
                asking = false;
                recent = [];
                _ = ClearAsync();
                return SearchPopupAfter.Refresh;
            case Answer.Cancel:
                asking = false;
                return SearchPopupAfter.Refresh;
            case RecentSearch { IsAvailable: false }:
                // Dimmed and captioned "No longer available": it stays so the user can remove it.
                return SearchPopupAfter.Refresh;
            case RecentSearch search:
                Run(search, context);
                return SearchPopupAfter.Close;
            default:
                return SearchPopupAfter.Close;
        }
    }

    /// <inheritdoc />
    public SearchPopupAfter RunHeaderAction()
    {
        asking = true;
        return SearchPopupAfter.Refresh;
    }

    /// <inheritdoc />
    public void Closed() => asking = false;

    /// <inheritdoc />
    public void Remove(SearchPopupRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Payload is RecentSearch search)
        {
            // Gone from the list at once; the stored copy follows.
            recent = [.. recent.Where(other => other.Id != search.Id)];
            _ = RemoveAsync(search);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        isDisposed = true;
        session.CurrentChanged -= OnLibraryChanged;
        if (registry is not null)
        {
            registry.CustomFieldsChanged -= OnCustomFieldsChanged;
        }

        Unwatch();
    }

    private static bool HasWordStartingWith(RecentSearch search, string typed)
    {
        var text = search.Mode == SearchHistoryMode.Text ? search.Text : search.SourceName ?? string.Empty;
        for (var start = text.IndexOf(typed, StringComparison.CurrentCultureIgnoreCase); start >= 0; start = text.IndexOf(typed, start + 1, StringComparison.CurrentCultureIgnoreCase))
        {
            if (start == 0 || !char.IsLetterOrDigit(text[start - 1]))
            {
                return true;
            }
        }

        return false;
    }

    private static Geometry? Icon(string key) =>
        Application.Current?.TryGetResource(key, null, out var resource) == true ? resource as Geometry : null;

    private DateTimeOffset Local(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, clock.LocalTimeZone);

    private SearchPopupRow ToRow(RecentSearch search, DateTimeOffset now)
    {
        var text = search.Mode switch
        {
            SearchHistoryMode.Similar when search.SimilarItemIds.Count > 1 => localizer.Format("SearchHistory_SimilarMany", search.SimilarItemIds.Count),
            SearchHistoryMode.Similar => localizer.Format("SearchHistory_Similar", search.SourceName ?? string.Empty),
            SearchHistoryMode.Image => search.SourceName ?? string.Empty,
            _ => search.Text,
        };
        var caption = search.IsAvailable ? FilterCaption(search) : localizer.Get("SearchHistory_Unavailable");
        var time = TimeText(search.ExecutedAt, now);
        var name = string.Join(", ", new[] { text, caption, time }.Where(part => !string.IsNullOrEmpty(part)));
        return new SearchPopupRow
        {
            Text = text,
            Caption = caption,
            Trailing = time,
            TrailingTooltip = Local(search.ExecutedAt).ToString("f", CultureInfo.CurrentCulture),
            Icon = Icon(search.Mode == SearchHistoryMode.Image ? "Icon.Image" : "Icon.History"),
            AutomationName = localizer.Format("SearchHistory_RowName", name),
            CanRemove = true,
            RemoveTooltip = localizer.Get("SearchHistory_Remove"),
            IsDimmed = !search.IsAvailable,
            Payload = search,
        };
    }

    // "Videos · Year: 2023 · Tag: beach", with "+2" after the first few.
    private string? FilterCaption(RecentSearch search)
    {
        if (filters is null || search.Filters.IsEmpty)
        {
            return null;
        }

        var texts = filters.Describe(search.Filters);
        if (texts.Count == 0)
        {
            return null;
        }

        var shown = string.Join(" · ", texts.Take(MostFilters));
        return texts.Count > MostFilters ? shown + " " + localizer.Format("SearchHistory_FilterMore", texts.Count - MostFilters) : shown;
    }

    // "Just now", "{n} min ago", "{n} h ago", "Yesterday", the weekday within the week, otherwise a short date (D777).
    private string TimeText(DateTimeOffset executedAt, DateTimeOffset now)
    {
        var local = Local(executedAt);
        var age = now - executedAt;
        if (age < TimeSpan.FromMinutes(1))
        {
            return localizer.Get("SearchHistory_JustNow");
        }

        if (age < TimeSpan.FromHours(1))
        {
            return localizer.Format("SearchHistory_MinutesAgo", (int)age.TotalMinutes);
        }

        var days = now.Date.Subtract(local.Date).Days;
        return age < TimeSpan.FromHours(24) && days == 0
            ? localizer.Format("SearchHistory_HoursAgo", (int)age.TotalHours)
            : days == 1 || (days == 0 && age >= TimeSpan.FromHours(24))
                ? localizer.Get("SearchHistory_Yesterday")
                : days is > 1 and < 7
                    ? local.ToString("ddd", CultureInfo.CurrentCulture)
                    : local.ToString("d", CultureInfo.CurrentCulture);
    }

    // The filters come first, so the box text and the filters change together as D778 says: one search, not two.
    private void Run(RecentSearch search, SearchPopupContext context)
    {
        // A picture loads later; its filters are applied with it, so a missing copy changes nothing.
        if (search.Mode != SearchHistoryMode.Image)
        {
            source.SetFilters(search.Filters);
        }

        switch (search.Mode)
        {
            case SearchHistoryMode.Text:
                if (context.SearchFor is { } searchFor)
                {
                    searchFor(search.Text);
                }
                else
                {
                    source.SetText(search.Text);
                }

                break;
            case SearchHistoryMode.Similar:
                source.SetSimilarTo(new SimilarSource(search.SimilarItemIds[0], search.SourceName ?? string.Empty) { ItemIds = search.SimilarItemIds });
                break;
            case SearchHistoryMode.Image:
                _ = RunImageAsync(search, context);
                break;
        }
    }

    private async Task RunImageAsync(RecentSearch search, SearchPopupContext context)
    {
        try
        {
            var image = await sender.Send(new LoadRecentSearchImageQuery(search.ImageFile ?? string.Empty, search.SourceName ?? string.Empty, search.MatchKey)).ConfigureAwait(false);
            if (image is null)
            {
                // The copy went missing since the list was read.
                Reload();
                return;
            }

            post(() =>
            {
                source.SetFilters(search.Filters);
                if (context.SearchWithPicture is { } searchWithPicture)
                {
                    searchWithPicture(image);
                }
                else
                {
                    source.SetReferenceImage(image);
                }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailed(ex, "run");
        }
    }

    private async Task RemoveAsync(RecentSearch search)
    {
        try
        {
            await sender.Send(new RemoveRecentSearchCommand(search.Id)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailed(ex, "remove");
            Reload();
        }
    }

    private async Task ClearAsync()
    {
        try
        {
            await sender.Send(new ClearRecentSearchesCommand()).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailed(ex, "clear");
            Reload();
        }
    }

    private void OnCustomFieldsChanged(object? sender, EventArgs e) => post(Reload);

    private void OnLibraryChanged(object? sender, EventArgs e)
    {
        post(() =>
        {
            recent = [];
            asking = false;
            Watch();
            Reload();
        });
    }

    private void Watch()
    {
        Unwatch();
        watched = session.Current;
        if (watched is not null)
        {
            watched.SearchHistory.Changed += OnHistoryChanged;
        }
    }

    private void Unwatch()
    {
        if (watched is not null)
        {
            watched.SearchHistory.Changed -= OnHistoryChanged;
            watched = null;
        }
    }

    // Raised on any thread, by a search recorded, an entry removed or the history cleared.
    private void OnHistoryChanged(object? sender, EventArgs e) => post(Reload);

    private void Reload()
    {
        if (!isDisposed)
        {
            Loading = LoadAsync();
        }
    }

    private async Task LoadAsync()
    {
        var version = Interlocked.Increment(ref loadVersion);
        try
        {
            var loaded = session.Current is null ? [] : await sender.Send(new GetRecentSearchesQuery()).ConfigureAwait(false);
            post(() =>
            {
                // A newer load, or a library switch, has the say.
                if (version == Volatile.Read(ref loadVersion) && !isDisposed)
                {
                    recent = loaded;
                }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The section is left out; Settings tells the user if they look there (design, "Error").
            LogFailed(ex, "read");
        }
    }

    private void LogFailed(Exception exception, string what) => logger.LogWarning(exception, "The recent searches couldn't be {What}", what);

    private enum Answer
    {
        Clear,
        Cancel,
    }
}
