using Avalonia.Controls;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.Views.Browser;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Tests.Browser;

/// <summary>
/// The message of an empty grid says why it's empty (MFC-1231).
/// </summary>
public sealed class EmptyGridMessageTests
{
    [Theory]
    [InlineData(0, 0, "Browser_Empty")]
    [InlineData(5, 5, "Browser_NoMatch")]
    [InlineData(0, 5, "Browser_EmptyScope")]
    [InlineData(0, 5, "Browser_NoFavorites", true)]
    [InlineData(0, 0, "Browser_Empty", true)]
    public Task TheMessage_SaysWhyNothingShows(int inScope, int inLibrary, string expected, bool favorites = false) => TestApp.RunAsync(async () =>
    {
        var sender = new CountingSender(inScope, inLibrary);
        var session = new FakeBrowserSession(open: false);
        var browse = new LibraryItemsSource(sender, session, new ManualClock());
        var source = new SearchResultSource(browse, sender);
        if (favorites)
        {
            browse.Scope = BrowseScope.Favorites;
        }

        // The results are empty whatever the scope holds, as when the filters match nothing.
        source.SetFilters(FilterState.Empty.Set(
            "media-type",
            new MultiSelectValue(["Video"])));
        var loader = new ThumbnailLoader(new FakeBrowserSession(), new FakeThumbnailCache(), new ThumbnailBitmapCache());
        var added = 0;
        var commands = new CommandRegistry([], TestLocalizer.EnUs(), new FakeCapabilityGate());
        commands.Add(new AppCommand(LibraryCommands.AddFolder, CommandGroups.Library, 1, "Command_AddFolder", () =>
        {
            added++;
            return Task.CompletedTask;
        }));
        var notice = new SearchNoticeViewModel(source, TestLocalizer.EnUs());
        var grid = new ThumbnailGridViewModel(source, loader, new FakeItemOpener(), new FakeJobSystem(), new FakeTileSizeSender(), new SelectionModel(() => source), notice: notice, clock: new ManualClock(), commands: commands);
        var view = new ThumbnailGridView { DataContext = grid };
        var window = new Window { Width = 1200, Height = 800, Content = view };
        window.Show();

        await grid.ActivateAsync();

        var texts = TestLocalizer.EnUs();
        await TestWait.UntilAsync(() => Shown(view, texts).Count == 1 && Shown(view, texts)[0] == expected, () => string.Join(", ", Shown(view, texts)));
        // Only the grid's message: the notice's result count stays hidden (D1471).
        var count = view.FindControl<TextBlock>("ResultCount")!;
        Assert.False(count.IsEffectivelyVisible);

        var addFolder = view.FindControl<Button>("EmptyAddFolderButton")!;
        Assert.Equal(expected == "Browser_Empty", addFolder.IsEffectivelyVisible);
        if (addFolder.IsEffectivelyVisible)
        {
            addFolder.Command!.Execute(null);
            Assert.Equal(1, added);
        }

        window.Close();
    });

    private static List<string> Shown(ThumbnailGridView view, Localizer texts)
    {
        string[] keys = ["Browser_Empty", "Browser_NoMatch", "Browser_EmptyScope", "Browser_NoFavorites"];
        var visible = view.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible).Select(block => block.Text).ToList();
        return [.. keys.Where(key => visible.Contains(texts.Get(key)))];
    }

    private sealed class CountingSender(int inScope, int inLibrary) : FakeSender
    {
        protected override object? Handle(object request) => request switch
        {
            CountLibraryItemsQuery { Filter: null } => inLibrary,
            CountLibraryItemsQuery => inScope,
            SearchMediaQuery => new MediaSearchResults(
                [],
                0,
                [],
                SearchMode.Keyword,
                SemanticSearchStatus.Used),
            _ => base.Handle(request),
        };
    }
}
