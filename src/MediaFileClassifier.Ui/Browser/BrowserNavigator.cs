using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Browser;

/// <summary>
/// Opens the media browser over given items, from a page that took its place or from a list such as Saved searches.
/// Use it on the UI thread.
/// </summary>
/// <param name="services">Gets the browser, its results and the navigation panel; they depend on the callers.</param>
public sealed class BrowserNavigator(IServiceProvider services)
{
    /// <summary>
    /// Shows the media browser with exactly the scope and the filters: the text, the picture or the "find similar" item
    /// and every other filter go. The navigation panel highlights the scope's entry, and the sort order stays.
    /// </summary>
    /// <param name="scope">The scope, e.g. <see cref="BrowseScope.All"/>.</param>
    /// <param name="filters">The only filters, or <see cref="FilterState.Empty"/> for none.</param>
    /// <param name="sort">How to sort the list, or <see langword="null"/> to keep the current sort.</param>
    public void Open(BrowseScope scope, FilterState filters, SortChoice? sort = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(filters);
        ShowBrowser();

        // Before the scope changes, as picking the entry does: the collection header reads the selected entry then.
        services.GetService<NavigationPanelViewModel>()?.HighlightScope(scope);
        SetScope(scope);
        if (services.GetService<SearchResultSource>() is not { } results)
        {
            return;
        }

        results.SetText(string.Empty);
        results.SetReferenceImage(null);
        results.ClearSimilar();
        results.SetFilters(filters);
        if (sort is not null)
        {
            results.SetSort(sort);
        }
    }

    /// <summary>
    /// Shows the media browser over the scope and leaves its search and filters as they are, for a caller that puts its
    /// own back, such as a saved search.
    /// </summary>
    /// <param name="scope">The scope.</param>
    public void OpenScope(BrowseScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ShowBrowser();
        SetScope(scope);
    }

    /// <summary>
    /// Shows the media browser with the scope, search and filters it has, e.g. when the user searches while a page covers
    /// it.
    /// </summary>
    public void ShowResults()
    {
        ShowBrowser();
        if (services.GetService<LibraryItemsSource>() is { } items)
        {
            services.GetService<NavigationPanelViewModel>()?.HighlightScope(items.Scope);
        }
    }

    private void ShowBrowser()
    {
        // Without thumbnails (some test containers) there are no browser pages to swap.
        if (services.GetService<IThumbnailCache>() is not null)
        {
            services.GetService<BrowserPages>()?.ShowBrowser();
        }
    }

    private void SetScope(BrowseScope scope)
    {
        if (services.GetService<LibraryItemsSource>() is { } items)
        {
            items.Scope = scope;
        }
    }
}
