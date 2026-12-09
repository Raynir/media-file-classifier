using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.Search.History;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Search.Filters;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.History;
using MediaFileClassifier.UseCases.Search.History.ClearRecentSearches;
using MediaFileClassifier.UseCases.Search.History.GetRecentSearches;
using MediaFileClassifier.UseCases.Search.History.LoadRecentSearchImage;
using MediaFileClassifier.UseCases.Search.History.RemoveRecentSearch;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Tests.Search.History;

/// <summary>
/// Tests for the Recent section of the search popup (E09-S08-T02, T03): its rows, how a chosen row runs the search
/// again, removing one, "Clear all", and that it follows the setting and the library.
/// </summary>
public sealed class RecentSearchesSectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly FilterState Videos = FilterState.Empty.Set("media-type", new MultiSelectValue(["Video"]));

    private readonly Localizer localizer = TestLocalizer.EnUs();
    private readonly ManualClock clock = new(Now, TimeZoneInfo.Utc);
    private readonly FakeBrowserSession session = new();
    private readonly InMemorySettingsStore settings = new();
    private readonly HistorySender sender = new();
    private readonly SearchResultSource source;

    public RecentSearchesSectionTests()
    {
        var registry = new FilterRegistry([TestFilters.MediaType, TestFilters.Favorites]);
        source = new SearchResultSource(new LibraryItemsSource(sender, new FakeBrowserSession(open: false), clock), sender, registry);
    }

    [Fact]
    public async Task EmptyBox_ShowsTheEightNewestRows_UnderTheHeaderWithClearAll()
    {
        sender.Recent.AddRange(Enumerable.Range(0, 12).Select(number => Text($"search {number}", minutesAgo: number + 1)));
        var section = await CreateAsync();

        var rows = section.GetRows(new SearchPopupContext(string.Empty, 0));

        Assert.Equal(Enumerable.Range(0, 8).Select(number => $"search {number}"), rows.Select(row => row.Text));
        Assert.Equal("Recent", section.Header);
        Assert.Equal("Clear all", section.HeaderAction);
        Assert.Equal(SearchPopupOrder.Recent, section.Order);
        Assert.All(rows, row => Assert.True(row.CanRemove));
    }

    [Fact]
    public async Task Typing_ShowsAtMostThreeRows_WhoseTextHasAWordStartingWithWhatIsTyped()
    {
        sender.Recent.AddRange(
        [
            Text("beach sunset", 1),
            Text("sunny day", 2),
            Text("Sunrise", 3),
            Text("sun and sea", 4),
            Text("a person's tan", 5),
            Text("unsung", 6),
        ]);
        var section = await CreateAsync();

        var rows = section.GetRows(new SearchPopupContext("sun", 3));

        Assert.Equal(["beach sunset", "sunny day", "Sunrise"], rows.Select(row => row.Text));

        // Only the start of a word counts: "un" is inside "sunset" and "sunny", but starts "unsung".
        Assert.Equal(["unsung"], section.GetRows(new SearchPopupContext("un", 2)).Select(row => row.Text));
    }

    [Fact]
    public async Task Rows_ShowTheModeInTheirText_TheTimeAsRelativeText_AndTheFullTimeInATooltip()
    {
        sender.Recent.AddRange(
        [
            Text("just now", 0),
            Text("minutes", 5),
            Text("hours", 180),
            Text("yesterday", 24 * 60),
            Text("this week", 3 * 24 * 60),
            Text("long ago", 20 * 24 * 60),
        ]);
        var section = await CreateAsync();

        var rows = section.GetRows(new SearchPopupContext(string.Empty, 0));

        Assert.Equal(["Just now", "5 min ago", "3 h ago", "Yesterday", Now.AddDays(-3).ToString("ddd", CultureInfo.CurrentCulture), Now.AddDays(-20).ToString("d", CultureInfo.CurrentCulture)], rows.Take(6).Select(row => row.Trailing));
        Assert.Equal(Now.AddMinutes(-5).ToString("f", CultureInfo.CurrentCulture), rows[1].TrailingTooltip);
        Assert.Contains("5 min ago", rows[1].AutomationName);
        Assert.Contains("Press Delete to remove", rows[1].AutomationName);
    }

    [Fact]
    public async Task SimilarAndImageSearches_ShowTheItemOrPictureName()
    {
        var item = Id<MediaItem>.New();
        sender.Recent.AddRange(
        [
            new RecentSearch(Id<SearchHistoryEntry>.New(), SearchHistoryMode.Similar, string.Empty, "IMG_1234.jpg", FilterState.Empty, [item], null, "k1", Now.AddDays(-30), true),
            new RecentSearch(Id<SearchHistoryEntry>.New(), SearchHistoryMode.Similar, string.Empty, "IMG_1.jpg", FilterState.Empty, [item, Id<MediaItem>.New()], null, "k2", Now.AddDays(-31), true),
            new RecentSearch(Id<SearchHistoryEntry>.New(), SearchHistoryMode.Image, string.Empty, "beach.jpg", FilterState.Empty, [], "x.webp", "k3", Now.AddDays(-32), true),
        ]);
        var section = await CreateAsync();

        var rows = section.GetRows(new SearchPopupContext(string.Empty, 0));

        Assert.Equal(["Similar to IMG_1234.jpg", "Similar to 2 items", "beach.jpg"], rows.Select(row => row.Text));
    }

    [Fact]
    public Task Rows_CarryTheFiltersAsACaption_ThreeAtMostAndHowManyMore() => TestApp.RunAsync(async () =>
    {
        var registry = new FilterRegistry([TestFilters.MediaType, TestFilters.Favorites, TestFilters.Flag("flag-a"), TestFilters.Flag("flag-b")]);
        var filterSource = new SearchResultSource(new LibraryItemsSource(sender, new FakeBrowserSession(open: false), clock), sender, registry);
        var bar = new FilterBarViewModel(filterSource, registry, localizer);
        var two = Videos.Set("favorite", new BooleanValue(true));
        var four = two.Set("flag-a", new BooleanValue(true)).Set("flag-b", new BooleanValue(true));
        sender.Recent.AddRange([Text("two filters", 1, two), Text("four filters", 2, four), Text("none", 3)]);
        var section = await CreateAsync(bar);

        var rows = section.GetRows(new SearchPopupContext(string.Empty, 0));

        Assert.Equal(string.Join(" · ", bar.Describe(two)), rows[0].Caption);
        Assert.Equal(2, bar.Describe(two).Count);
        Assert.Equal(string.Join(" · ", bar.Describe(four).Take(3)) + " +1", rows[1].Caption);
        Assert.Null(rows[2].Caption);
    });

    [Fact]
    public async Task ASearchWhoseItemsOrPictureAreGone_IsDimmed_CaptionedNoLongerAvailable_AndDoesNothingWhenChosen()
    {
        var gone = new RecentSearch(Id<SearchHistoryEntry>.New(), SearchHistoryMode.Similar, string.Empty, "IMG_9.jpg", FilterState.Empty, [Id<MediaItem>.New()], null, "k", Now.AddMinutes(-1), IsAvailable: false);
        sender.Recent.Add(gone);
        var section = await CreateAsync();
        var row = Assert.Single(section.GetRows(new SearchPopupContext(string.Empty, 0)));

        Assert.True(row.IsDimmed);
        Assert.Equal("No longer available", row.Caption);
        Assert.Equal(SearchPopupAfter.Refresh, section.Activate(row, Context()));
        Assert.Null(source.SimilarTo);
        Assert.True(row.CanRemove);
    }

    [Fact]
    public async Task ChoosingATextSearch_PutsBackItsFilters_AndSearchesItsTextAtOnce()
    {
        sender.Recent.Add(Text("beach", 1, Videos));
        var section = await CreateAsync();
        string? searched = null;
        var row = Assert.Single(section.GetRows(new SearchPopupContext(string.Empty, 0)));

        var after = section.Activate(row, Context(text => searched = text));

        Assert.Equal(SearchPopupAfter.Close, after);
        Assert.Equal("beach", searched);
        Assert.Equal(Videos, source.Filters);
    }

    [Fact]
    public async Task ChoosingASearchReplacesTheFiltersInForce_EvenWithNone()
    {
        source.SetFilters(Videos);
        sender.Recent.Add(Text("beach", 1));
        var section = await CreateAsync();

        section.Activate(Assert.Single(section.GetRows(new SearchPopupContext(string.Empty, 0))), Context(_ => { }));

        Assert.True(source.Filters.IsEmpty);
    }

    [Fact]
    public async Task ChoosingASimilarSearch_StartsItWithAllItsItems()
    {
        Id<MediaItem>[] items = [Id<MediaItem>.New(), Id<MediaItem>.New()];
        sender.Recent.Add(new RecentSearch(Id<SearchHistoryEntry>.New(), SearchHistoryMode.Similar, string.Empty, "IMG_1.jpg", Videos, items, null, "k", Now.AddMinutes(-1), true));
        var section = await CreateAsync();

        section.Activate(Assert.Single(section.GetRows(new SearchPopupContext(string.Empty, 0))), Context());

        Assert.Equal(items, source.SimilarTo!.ItemIds);
        Assert.Equal("IMG_1.jpg", source.SimilarTo.Name);
        Assert.Equal(Videos, source.Filters);
    }

    [Fact]
    public async Task ChoosingAnImageSearch_ReadsTheStoredCopy_AndSearchesWithIt()
    {
        var picture = new ReferenceImage(new AiImage(new byte[] { 1 }, "image/webp", "beach.jpg"), "beach.jpg");
        sender.Picture = picture;
        sender.Recent.Add(new RecentSearch(Id<SearchHistoryEntry>.New(), SearchHistoryMode.Image, string.Empty, "beach.jpg", Videos, [], "abc.webp", "key-1", Now.AddMinutes(-1), true));
        var section = await CreateAsync();
        ReferenceImage? shown = null;

        section.Activate(Assert.Single(section.GetRows(new SearchPopupContext(string.Empty, 0))), Context(picture: image => shown = image));

        Assert.Same(picture, shown);
        Assert.Equal(new LoadRecentSearchImageQuery("abc.webp", "beach.jpg", "key-1"), sender.Loaded);
        Assert.Equal(Videos, source.Filters);
    }

    [Fact]
    public async Task ChoosingAnImageSearch_WhoseCopyWentMissing_ShowsNothing_AndReloadsTheList()
    {
        sender.Picture = null;
        sender.Recent.Add(new RecentSearch(Id<SearchHistoryEntry>.New(), SearchHistoryMode.Image, string.Empty, "beach.jpg", FilterState.Empty, [], "abc.webp", "key-1", Now.AddMinutes(-1), true));
        var section = await CreateAsync();
        var shown = false;
        var loads = sender.Reads;

        section.Activate(Assert.Single(section.GetRows(new SearchPopupContext(string.Empty, 0))), Context(picture: _ => shown = true));
        await section.Loading;

        Assert.False(shown);
        Assert.True(sender.Reads > loads);
    }

    [Fact]
    public async Task Remove_TakesTheRowOutAtOnce_AndRemovesTheEntry()
    {
        var first = Text("beach", 1);
        sender.Recent.AddRange([first, Text("car", 2)]);
        var section = await CreateAsync();
        var row = section.GetRows(new SearchPopupContext(string.Empty, 0))[0];

        section.Remove(row);

        Assert.Equal(["car"], section.GetRows(new SearchPopupContext(string.Empty, 0)).Select(each => each.Text));
        Assert.Equal(first.Id, Assert.Single(sender.Removed));
    }

    [Fact]
    public async Task ClearAll_AsksInPlace_CancelKeepsTheList_ClearEmptiesItAndTheSectionGoesAway()
    {
        sender.Recent.AddRange([Text("beach", 1), Text("car", 2)]);
        var section = await CreateAsync();

        Assert.Equal(SearchPopupAfter.Refresh, section.RunHeaderAction());
        var question = section.GetRows(new SearchPopupContext(string.Empty, 0));

        Assert.Equal("Clear all recent searches?", section.Header);
        Assert.Equal(["Clear", "Cancel"], question.Select(row => row.Text));
        Assert.Null(section.HeaderAction);

        Assert.Equal(SearchPopupAfter.Refresh, section.Activate(question[1], Context()));
        Assert.Equal("Recent", section.Header);
        Assert.Equal(2, section.GetRows(new SearchPopupContext(string.Empty, 0)).Count);
        Assert.Equal(0, sender.Clears);

        section.RunHeaderAction();
        question = section.GetRows(new SearchPopupContext(string.Empty, 0));
        Assert.Equal(SearchPopupAfter.Refresh, section.Activate(question[0], Context()));

        Assert.Equal(1, sender.Clears);
        Assert.Empty(section.GetRows(new SearchPopupContext(string.Empty, 0)));
        Assert.Null(section.HeaderAction);
    }

    [Fact]
    public async Task TheQuestionIsDroppedWhenThePopupCloses()
    {
        sender.Recent.Add(Text("beach", 1));
        var section = await CreateAsync();
        section.RunHeaderAction();

        section.Closed();

        Assert.Equal("Recent", section.Header);
        Assert.Equal("beach", Assert.Single(section.GetRows(new SearchPopupContext(string.Empty, 0))).Text);
    }

    [Fact]
    public async Task WithRememberingOff_TheSectionHasNoRows_AndTurnedOnItHasThemAgain()
    {
        sender.Recent.Add(Text("beach", 1));
        var section = await CreateAsync();

        settings.SetValue(SearchHistorySettings.RememberRecent, false);
        Assert.Empty(section.GetRows(new SearchPopupContext(string.Empty, 0)));

        settings.SetValue(SearchHistorySettings.RememberRecent, true);
        Assert.Single(section.GetRows(new SearchPopupContext(string.Empty, 0)));
    }

    [Fact]
    public async Task ARecordedSearch_AndALibrarySwitch_ReloadTheList()
    {
        var section = await CreateAsync();
        Assert.Empty(section.GetRows(new SearchPopupContext(string.Empty, 0)));

        sender.Recent.Add(Text("beach", 1));
        ((FakeSearchHistoryEvents)session.Current!.SearchHistory).RaiseChanged();
        await section.Loading;
        Assert.Equal("beach", Assert.Single(section.GetRows(new SearchPopupContext(string.Empty, 0))).Text);

        sender.Recent.Clear();
        sender.Recent.Add(Text("other library", 1));
        await session.SetCurrentAsync(new FakeBrowserSession().Current);
        await section.Loading;
        Assert.Equal("other library", Assert.Single(section.GetRows(new SearchPopupContext(string.Empty, 0))).Text);
    }

    [Fact]
    public async Task FocusingTheBoxAndChoosingARow_RunsTheSearch_InTwoClicksOrFewer()
    {
        sender.Recent.Add(Text("beach", 1, Videos));
        var section = await CreateAsync();
        var popup = new SearchPopupViewModel([section]);
        string? searched = null;
        popup.ContextSource = () => Context(text => searched = text);

        popup.SetBoxFocus(true);
        Assert.True(popup.IsOpen);
        popup.Activate(popup.Items.Single(item => item.IsRow));

        Assert.Equal("beach", searched);
        Assert.Equal(Videos, source.Filters);
        Assert.False(popup.IsOpen);
    }

    private static SearchPopupContext Context(Action<string>? searchFor = null, Action<ReferenceImage>? picture = null) =>
        new(string.Empty, 0) { SearchFor = searchFor, SearchWithPicture = picture };

    private RecentSearch Text(string text, int minutesAgo, FilterState? filters = null) =>
        new(Id<SearchHistoryEntry>.New(), SearchHistoryMode.Text, text, null, filters ?? FilterState.Empty, [], null, "key-" + text, Now.AddMinutes(-minutesAgo), true);

    private async Task<RecentSearchesSection> CreateAsync(FilterBarViewModel? bar = null)
    {
        var section = new RecentSearchesSection(sender, source, session, settings, localizer, bar, clock, action => action());
        await section.Loading;
        return section;
    }

    private sealed class HistorySender : FakeSender
    {
        public List<RecentSearch> Recent { get; } = [];

        public List<Id<SearchHistoryEntry>> Removed { get; } = [];

        public int Clears { get; private set; }

        public int Reads { get; private set; }

        public ReferenceImage? Picture { get; set; }

        public LoadRecentSearchImageQuery? Loaded { get; private set; }

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case GetRecentSearchesQuery:
                    Reads++;
                    return (IReadOnlyList<RecentSearch>)[.. Recent];
                case RemoveRecentSearchCommand remove:
                    Removed.Add(remove.Id);
                    return Recent.RemoveAll(search => search.Id == remove.Id) > 0;
                case ClearRecentSearchesCommand:
                    Clears++;
                    var count = Recent.Count;
                    Recent.Clear();
                    return count;
                case LoadRecentSearchImageQuery load:
                    Loaded = load;
                    return Picture;
                default:
                    return base.Handle(request);
            }
        }
    }
}
