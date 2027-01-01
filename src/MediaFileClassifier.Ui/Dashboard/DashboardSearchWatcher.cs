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
        results.Changed += OnSearchChanged;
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
            source.Changed -= OnSearchChanged;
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
    private void OnSearchChanged(object? sender, EventArgs e)
    {
        if (sender is not SearchResultSource results)
        {
            return;
        }

        var now = Read(results);
        if (now.Equals(known))
        {
            return;
        }

        known = now;
        if (!results.IsRestoringFilters)
        {
            UiDispatch.Post(Open);
        }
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
