using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.CustomFields;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Browser;

/// <summary>
/// Opening the media browser over given items (<see cref="BrowserNavigator"/>), also through the callers that leave their
/// page for a filtered browser: only their filter is left, over the whole library.
/// </summary>
public sealed class BrowserNavigatorTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(fullStack: true);

    private LibraryItemsSource Items => app.Services.GetRequiredService<LibraryItemsSource>();

    private SearchResultSource Results => app.Services.GetRequiredService<SearchResultSource>();

    private NavigationPanelViewModel Panel => app.Services.GetRequiredService<NavigationPanelViewModel>();

    [Fact]
    public Task TagItems_ReplaceTheScopeTheTextAndTheFilters() => TestApp.RunAsync(() =>
    {
        StartElsewhere();

        app.Services.GetRequiredService<ITagItemsNavigator>().ShowItems(TagName.From("dog"));

        AssertOnly(FilterState.Empty.Set(QueryFilterIds.Tags, new IncludeExcludeValue(["dog"], null, true)));
    });

    [Fact]
    public Task CustomFieldItems_ReplaceTheScopeTheTextAndTheFilters() => TestApp.RunAsync(() =>
    {
        StartElsewhere();
        var ids = new[] { Id<MediaItem>.New() };

        app.Services.GetRequiredService<CustomFieldItemsNavigator>().Show(ids, "1 item");

        AssertOnly(FilterState.Empty.Set(ItemListValue.FilterId, new ItemListValue(ids, "1 item")));
    });

    [Fact]
    public Task Open_WithAnotherScope_HighlightsItsEntry() => TestApp.RunAsync(() =>
    {
        StartElsewhere();

        app.Services.GetRequiredService<BrowserNavigator>().Open(BrowseScope.Favorites, FilterState.Empty);

        AssertOnly(FilterState.Empty, BrowseScope.Favorites, LibraryNavigation.FavoritesKey);
    });

    // The collection header reads the selected entry when the scope changes.
    [Fact]
    public Task Open_HighlightsTheEntryBeforeTheScopeChanges() => TestApp.RunAsync(() =>
    {
        StartElsewhere();
        string? highlighted = null;
        Items.Changed += (_, _) => highlighted = Panel.SelectedEntry?.Key;

        app.Services.GetRequiredService<BrowserNavigator>().Open(BrowseScope.Favorites, FilterState.Empty);

        Assert.Equal(LibraryNavigation.FavoritesKey, highlighted);
    });

    [Fact]
    public Task Open_WithAScopeThePanelDoesntList_KeepsTheHighlightedEntry() => TestApp.RunAsync(() =>
    {
        StartElsewhere();
        var folder = new FolderScope(Id<IndexedFolder>.New());

        app.Services.GetRequiredService<BrowserNavigator>().Open(folder, FilterState.Empty);

        AssertOnly(FilterState.Empty, folder, LibraryNavigation.TagsKey);
    });

    [Fact]
    public Task OpenScope_KeepsTheTextTheFiltersAndTheHighlightedEntry() => TestApp.RunAsync(() =>
    {
        StartElsewhere();
        var filters = Results.Filters;

        app.Services.GetRequiredService<BrowserNavigator>().OpenScope(BrowseScope.All);

        Assert.False(app.Services.GetRequiredService<BrowserPages>().IsTagsShown);
        Assert.Equal(BrowseScope.All, Items.Scope);
        Assert.Equal("beach", Results.Capture().Text);
        Assert.Equal(filters, Results.Filters);
        Assert.Equal(LibraryNavigation.TagsKey, Panel.SelectedEntry?.Key);
    });

    [Fact]
    public Task ShowResults_KeepsTheSearch_AndHighlightsTheScopesEntry() => TestApp.RunAsync(() =>
    {
        StartElsewhere();
        Items.Scope = BrowseScope.Favorites;
        var filters = Results.Filters;

        app.Services.GetRequiredService<BrowserNavigator>().ShowResults();

        Assert.False(app.Services.GetRequiredService<BrowserPages>().IsTagsShown);
        Assert.Equal(BrowseScope.Favorites, Items.Scope);
        Assert.Equal("beach", Results.Capture().Text);
        Assert.Equal(filters, Results.Filters);
        Assert.Equal(LibraryNavigation.FavoritesKey, Panel.SelectedEntry?.Key);
    });

    public ValueTask DisposeAsync() => app.DisposeAsync();

    // The Tags page over a browser with a folder, a text and a filter.
    private void StartElsewhere()
    {
        Items.Scope = new FolderScope(Id<IndexedFolder>.New());
        Results.SetText("beach");
        Results.SetFilters(FilterState.Empty
            .Set(QueryFilterIds.Tags, new IncludeExcludeValue(["cat"], null, true))
            .Set(ItemListValue.FilterId, new ItemListValue([Id<MediaItem>.New()], "old")));
        app.Services.GetRequiredService<BrowserPages>().ShowTags();
        Panel.HighlightEntry(LibraryNavigation.SectionKey, LibraryNavigation.TagsKey);
    }

    private void AssertOnly(FilterState expected, BrowseScope? scope = null, string entry = LibraryNavigation.AllMediaKey)
    {
        Assert.False(app.Services.GetRequiredService<BrowserPages>().IsTagsShown);
        Assert.Equal(scope ?? BrowseScope.All, Items.Scope);
        Assert.Equal(entry, Panel.SelectedEntry?.Key);
        var search = Results.Capture();
        Assert.Equal(string.Empty, search.Text);
        Assert.Equal(expected, Results.Filters);
    }
}
