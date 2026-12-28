using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.Ui.ViewModels.Tags;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tags;

/// <summary>
/// Leaves the Tags page for the items with a tag.
/// </summary>
public interface ITagItemsNavigator
{
    /// <summary>
    /// Shows All media filtered to the items with a tag.
    /// </summary>
    /// <param name="tag">The tag.</param>
    void ShowItems(TagName tag);

    /// <summary>
    /// Goes to the Changes tab of the Tags page.
    /// </summary>
    void ShowChanges();
}

/// <summary>
/// Shows the items in the media browser.
/// </summary>
/// <param name="services">Gets the browser, its results and the navigation panel; they depend on the page.</param>
public sealed class TagItemsNavigator(IServiceProvider services) : ITagItemsNavigator
{
    /// <inheritdoc />
    public void ShowChanges()
    {
        var pages = services.GetRequiredService<BrowserPages>();
        pages.ShowBrowser();
        pages.ShowTags();
        services.GetService<NavigationPanelViewModel>()?.HighlightEntry(LibraryNavigation.SectionKey, LibraryNavigation.TagsKey);
        if (services.GetService<TagsViewModel>() is { } tags)
        {
            tags.SelectedTab = TagPageTab.Changes;
        }
    }

    /// <inheritdoc />
    public void ShowItems(TagName tag)
    {
        services.GetRequiredService<BrowserPages>().ShowBrowser();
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
        source.SetFilters(FilterState.Empty.Set(QueryFilterIds.Tags, new IncludeExcludeValue([tag.Value], null, true)));
    }
}
