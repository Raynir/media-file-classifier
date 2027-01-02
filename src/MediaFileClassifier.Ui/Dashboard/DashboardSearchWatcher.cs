using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// Opens the media browser when the user searches or filters in the toolbar while the dashboard covers it, so the results
/// show (MFC-864). Clearing a search opens nothing, and neither do filters that come back with the library.
/// </summary>
/// <param name="services">Gets the search and the browser, which depend on the navigation panel.</param>
public sealed class DashboardSearchWatcher(IServiceProvider services)
{
    private SearchResultSource? source;
    private SearchBarViewModel? searchBar;
    private EventHandler? searchChanged;
    private (string Text, object? Image, object? Similar, FilterState Filters) known;

    /// <summary>
    /// Starts watching the search.
    /// </summary>
    public void Start()
    {
        if (source is not null || services.GetService<SearchResultSource>() is not { } results)
        {
            return;
        }

        // What was typed just before the page opened belongs to the browser.
        searchBar = services.GetService<SearchBarViewModel>();
        searchBar?.SubmitPending();
        source = results;
        known = Read(results);

        // One handler per start: an event raised before the page was left can still arrive once it shows again.
        EventHandler handler = null!;
        handler = (_, _) => OnSearchChanged(results, handler);
        searchChanged = handler;
        results.Changed += handler;
        if (searchBar is not null)
        {
            searchBar.Submitted += OnSubmitted;
        }
    }

    /// <summary>
    /// Stops watching.
    /// </summary>
    public void Stop()
    {
        if (source is not null)
        {
            source.Changed -= searchChanged;
            searchChanged = null;
            source = null;
        }

        if (searchBar is not null)
        {
            searchBar.Submitted -= OnSubmitted;
            searchBar = null;
        }
    }

    private static (string Text, object? Image, object? Similar, FilterState Filters) Read(SearchResultSource results) =>
        (results.Text, results.ReferenceImage, results.SimilarTo, results.Filters);

    // It is raised on any thread, and also when only the items or the sort order changed.
    // What changed is read at once and compared on the UI thread, which starts and stops the watching (MFC-1268).
    private void OnSearchChanged(SearchResultSource results, EventHandler handler)
    {
        var now = Read(results);
        var isRestoring = results.IsRestoringFilters;
        UiDispatch.Post(() =>
        {
            // The page was left meanwhile, or a newer change that was handled already overtook this one.
            if (!ReferenceEquals(searchChanged, handler) || now.Equals(known) || known.Equals(Read(results)))
            {
                return;
            }

            known = now;
            if (!isRestoring)
            {
                Open();
            }
        });
    }

    // Enter on the text that was searched before changes nothing in the results, but the user wants to see them.
    private void OnSubmitted(object? sender, EventArgs e) => Open();

    private void Open()
    {
        // Left meanwhile, or the search was cleared.
        if (source is { } results && (results.IsSearchContext || !results.Filters.IsEmpty))
        {
            services.GetService<BrowserNavigator>()?.ShowResults();
        }
    }
}
