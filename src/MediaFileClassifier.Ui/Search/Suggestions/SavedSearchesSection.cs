using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.SavedSearches;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.SavedSearches.GetSavedSearches;
using MediaFileClassifier.UseCases.Search.Suggestions;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Search.Suggestions;

/// <summary>
/// The Saved searches section of the search popup (E09-S07-T02, D773): up to <see cref="EmptyLimit"/> saved searches
/// under an empty box and up to <see cref="TypingLimit"/> whose name has a word starting with what is typed, A to Z.
/// Choosing one opens it like its entry in the navigation panel does: the media browser over the whole library, then the
/// search again (D816). The list is a copy kept in memory, reloaded when a library opens or the saved searches change.
/// </summary>
public sealed class SavedSearchesSection : ISearchPopupSection, IDisposable
{
    /// <summary>
    /// The most rows under an empty box.
    /// </summary>
    public const int EmptyLimit = 5;

    /// <summary>
    /// The most rows while typing.
    /// </summary>
    public const int TypingLimit = 3;

    private readonly ISender sender;
    private readonly SavedSearchManager manager;
    private readonly Localizer localizer;
    private readonly ILibrarySession session;
    private readonly BrowserPages? pages;
    private readonly LibraryItemsSource? items;
    private readonly Action<Action> post;
    private readonly ILogger logger;
    private IReadOnlyList<Saved> saved = [];
    private int loadVersion;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SavedSearchesSection"/> class and starts reading the list.
    /// </summary>
    /// <param name="sender">Reads the saved searches.</param>
    /// <param name="manager">Opens a saved search and tells when the list changed.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="session">Holds the open library.</param>
    /// <param name="pages">Swaps pages such as Duplicates with the media browser, or <see langword="null"/>.</param>
    /// <param name="items">The media browser's items, whose scope opening sets to the whole library, or <see langword="null"/>.</param>
    /// <param name="post">Runs an action on the UI thread, or <see langword="null"/> for the Avalonia dispatcher.</param>
    /// <param name="logger">Logs a list that couldn't be read.</param>
    public SavedSearchesSection(
        ISender sender,
        SavedSearchManager manager,
        Localizer localizer,
        ILibrarySession session,
        BrowserPages? pages = null,
        LibraryItemsSource? items = null,
        Action<Action>? post = null,
        ILogger<SavedSearchesSection>? logger = null)
    {
        this.sender = sender;
        this.manager = manager;
        this.localizer = localizer;
        this.session = session;
        this.pages = pages;
        this.items = items;
        this.post = post ?? (action => Dispatcher.UIThread.Post(action));
        this.logger = logger ?? NullLogger<SavedSearchesSection>.Instance;
        manager.Changed += OnChanged;
        session.CurrentChanged += OnLibraryChanged;
        Loading = LoadAsync();
    }

    /// <inheritdoc />
    public int Order => SearchPopupOrder.Saved;

    /// <inheritdoc />
    public string Header => localizer.Get("SearchPopup_Saved_Header");

    /// <inheritdoc />
    public SearchPopupMode Modes => SearchPopupMode.Any;

    /// <summary>
    /// Gets the task of the last read of the list, for tests.
    /// </summary>
    internal Task Loading { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<SearchPopupRow> GetRows(SearchPopupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var wanted = SuggestionMatcher.Fold(context.Text.Trim());
        var matches = wanted.Length == 0
            ? saved.Take(EmptyLimit)
            : saved.Where(search => search.Words.Any(word => word.StartsWith(wanted, StringComparison.Ordinal))).Take(TypingLimit);
        return [.. matches.Select(ToRow)];
    }

    /// <inheritdoc />
    public SearchPopupAfter Activate(SearchPopupRow row, SearchPopupContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(context);
        if (row.Payload is Saved search)
        {
            // As its entry in the navigation panel does: the whole library in the media browser (D816).
            pages?.ShowBrowser();
            if (items is not null)
            {
                items.Scope = BrowseScope.All;
            }

            _ = manager.OpenAsync(search.Id);
        }

        return SearchPopupAfter.Close;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        disposed = true;
        manager.Changed -= OnChanged;
        session.CurrentChanged -= OnLibraryChanged;
    }

    private static Geometry? Icon(string key) =>
        Application.Current?.TryGetResource(key, null, out var resource) == true ? resource as Geometry : null;

    private SearchPopupRow ToRow(Saved search) => new()
    {
        Text = search.Name,
        Icon = Icon("Icon.Star"),
        AutomationName = localizer.Format("SearchPopup_Saved_RowName", search.Name),
        Payload = search,
    };

    private void OnChanged(object? sender, EventArgs e) => post(Reload);

    private void OnLibraryChanged(object? sender, EventArgs e) =>
        post(() =>
        {
            saved = [];
            Reload();
        });

    private void Reload()
    {
        if (!disposed)
        {
            Loading = LoadAsync();
        }
    }

    private async Task LoadAsync()
    {
        var version = Interlocked.Increment(ref loadVersion);
        try
        {
            var loaded = session.Current is null ? [] : await sender.Send(new GetSavedSearchesQuery()).ConfigureAwait(false);
            var list = loaded.Select(summary => new Saved(summary.Id, summary.Name, SuggestionMatcher.WordKeys(summary.Name))).ToList();
            post(() =>
            {
                // A newer read, or a library switch, has the say.
                if (version == Volatile.Read(ref loadVersion) && !disposed)
                {
                    saved = list;
                }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "The saved searches couldn't be read for the search popup");
        }
    }

    private sealed record Saved(Id<SavedSearch> Id, string Name, IReadOnlyList<string> Words);
}
