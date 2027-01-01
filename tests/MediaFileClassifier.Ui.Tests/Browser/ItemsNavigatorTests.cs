using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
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
/// The callers that leave their page for a filtered browser: only their filter is left, over the whole library.
/// </summary>
public sealed class ItemsNavigatorTests : IAsyncDisposable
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

    private void AssertOnly(FilterState expected)
    {
        Assert.False(app.Services.GetRequiredService<BrowserPages>().IsTagsShown);
        Assert.Equal(BrowseScope.All, Items.Scope);
        Assert.Equal(LibraryNavigation.AllMediaKey, Panel.SelectedEntry?.Key);
        var search = Results.Capture();
        Assert.Equal(string.Empty, search.Text);
        Assert.Equal(expected, Results.Filters);
    }
}
