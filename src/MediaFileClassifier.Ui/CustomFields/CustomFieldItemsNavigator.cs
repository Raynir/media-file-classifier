using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.CustomFields;

/// <summary>
/// Shows a temporary list of items in the media browser, with a chip that removes it.
/// </summary>
/// <param name="services">Gets the browser, its results and the navigation panel; they depend on the page.</param>
public sealed class CustomFieldItemsNavigator(IServiceProvider services)
{
    /// <summary>
    /// Shows All media narrowed to the items.
    /// </summary>
    /// <param name="ids">The items.</param>
    /// <param name="label">What the chip says.</param>
    public void Show(IReadOnlyList<Id<MediaItem>> ids, string label)
    {
        services.GetService<BrowserPages>()?.ShowBrowser();
        services.GetService<NavigationPanelViewModel>()?.HighlightEntry(LibraryNavigation.SectionKey, LibraryNavigation.AllMediaKey);
        if (services.GetService<LibraryItemsSource>() is { } browse)
        {
            browse.Scope = BrowseScope.All;
        }

        if (services.GetService<SearchResultSource>() is not { } source)
        {
            return;
        }

        source.SetText(string.Empty);
        source.SetReferenceImage(null);
        source.ClearSimilar();
        source.SetFilters(FilterState.Empty.Set(ItemListValue.FilterId, new ItemListValue(ids, label)));
    }
}
