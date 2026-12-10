using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.Ui.Search.Suggestions;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Search.Popup;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediaFileClassifier.UseCases.Search.Suggestions;
using MediaFileClassifier.UseCases.Search.Suggestions.LoadSuggestionData;

namespace MediaFileClassifier.Ui.Tests.Search.Suggestions;

/// <summary>
/// The "Filter by" section of the search popup (E09-S07-T02): which word it matches, the tag and collection rows, the
/// captions, the values already in the filter, and its place in the popup.
/// </summary>
public sealed class FilterBySectionTests
{
    private readonly Localizer localizer = TestLocalizer.EnUs();
    private readonly ManualClock clock = new();
    private readonly DataSender sender = new();
    private readonly FakeBrowserSession session = new(open: false);
    private readonly SearchResultSource source;

    public FilterBySectionTests()
    {
        source = new SearchResultSource(new LibraryItemsSource(sender, new FakeBrowserSession(open: false), clock), sender, new FilterRegistry([]));
    }

    [Fact]
    public Task Typing_OffersTagsMostUsedFirst_AndCollectionsBelow_WithCaptionsOnlyWhenBothKindsShow() => TestApp.RunAsync(async () =>
    {
        using var cache = await LoadedAsync(Beaches());
        var section = new FilterBySection(cache, source, localizer);

        var rows = section.GetRows(new SearchPopupContext("sunset be", 9));

        Assert.Equal(["beach", "beach party", "Beach trips"], rows.Select(row => row.Text));
        Assert.Equal(["128", "14", "52"], rows.Select(row => row.Trailing));
        Assert.Equal(["Tag", "Tag", "Collection"], rows.Select(row => row.Caption));
        Assert.Equal(["Tag beach, 128 items", "Tag beach party, 14 items", "Collection Beach trips, 52 items"], rows.Select(row => row.AutomationName));
    });

    [Fact]
    public Task OneKindOnly_HasNoCaption_AndANestedCollectionShowsItsPath() => TestApp.RunAsync(async () =>
    {
        var data = new SuggestionData([], [new CollectionSource("c1", "Beach", ["Trips", "Beach"], null)], [], []);
        using var cache = await LoadedAsync(data);
        var section = new FilterBySection(cache, source, localizer);

        var row = Assert.Single(section.GetRows(new SearchPopupContext("be", 2)));

        Assert.Equal("Trips › Beach", row.Text);
        Assert.Null(row.Caption);
        Assert.Null(row.Trailing);
        Assert.Equal("Collection Trips › Beach", row.AutomationName);
    });

    [Theory]
    [InlineData("be", 2, true)]
    [InlineData("sunset be", 9, true)]
    [InlineData("sunset be", 4, true)]
    [InlineData("sunset be", 7, false)]
    [InlineData("be xyz", 6, false)]
    [InlineData("\"be", 3, false)]
    [InlineData("-be", 3, false)]
    [InlineData("tag:be", 6, false)]
    [InlineData("be ", 3, false)]
    [InlineData("", 0, false)]
    public Task OnlyAPlainWordBeforeTheCaret_IsMatched(string text, int caret, bool offers) => TestApp.RunAsync(async () =>
    {
        using var cache = await LoadedAsync(Beaches());
        var section = new FilterBySection(cache, source, localizer);

        var rows = section.GetRows(new SearchPopupContext(text, caret));

        Assert.Equal(offers, rows.Count > 0);
    });

    [Fact]
    public Task ValuesAlreadyInTheFilter_AreNotOffered() => TestApp.RunAsync(async () =>
    {
        using var cache = await LoadedAsync(Beaches());
        var section = new FilterBySection(cache, source, localizer);
        source.SetFilters(FilterState.Empty
            .Set(QueryFilterIds.Tags, new IncludeExcludeValue(["Beach"], ["beach party"], matchAll: true))
            .Set(QueryFilterIds.Collection, new MultiSelectValue([SubOptionValue.With("c1")])));

        Assert.Empty(section.GetRows(new SearchPopupContext("be", 2)));
    });

    [Fact]
    public Task TheSection_ShowsUnderFilterBy_AheadOfOtherSections_AndOnlyWhileTyping() => TestApp.RunAsync(async () =>
    {
        using var cache = await LoadedAsync(Beaches());
        var section = new FilterBySection(cache, source, localizer);
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1") { Modes = SearchPopupMode.Any };
        var host = new SearchPopupViewModel([recent, section]);
        host.SetBoxFocus(true);

        host.Update(new SearchPopupContext("be", 2));

        Assert.Equal(["Recent", "r1", "Filter by", "beach", "beach party", "Beach trips"], host.Items.Select(item => item.Text));
        Assert.Equal(SearchPopupOrder.Tags, section.Order);
        Assert.Equal(SearchPopupMode.Typing, section.Modes);
    });

    [Fact]
    public Task ChoosingATag_AddsItToTheTagsFilter_RemovesTheWord_AndAsksAgain() => TestApp.RunAsync(async () =>
    {
        using var cache = await LoadedAsync(Beaches());
        var section = new FilterBySection(cache, source, localizer);
        source.SetFilters(FilterState.Empty.Set(QueryFilterIds.Tags, new IncludeExcludeValue(["sunset"], ["dark"], matchAll: false)));
        var edits = new List<(int Start, int Length, string With)>();
        var context = new SearchPopupContext("cats be dogs", 7) { ReplaceText = (start, length, with) => edits.Add((start, length, with)) };
        var row = section.GetRows(context)[0];

        var after = section.Activate(row, context);

        Assert.Equal(SearchPopupAfter.Refresh, after);
        var tags = Assert.IsType<IncludeExcludeValue>(source.Filters.Get(QueryFilterIds.Tags));
        Assert.Equal(["beach", "sunset"], tags.Include.Order());
        Assert.Equal(["dark"], tags.Exclude);
        Assert.False(tags.MatchAll);
        Assert.Equal((5, 3, string.Empty), Assert.Single(edits));
    });

    [Fact]
    public Task ChoosingACollection_AddsItWithItsSubCollections_AndTheWordAtTheEndLeavesNoSpaceBehind() => TestApp.RunAsync(async () =>
    {
        using var cache = await LoadedAsync(Beaches());
        var section = new FilterBySection(cache, source, localizer);
        var edits = new List<(int Start, int Length, string With)>();
        var context = new SearchPopupContext("cats Beach t", 12) { ReplaceText = (start, length, with) => edits.Add((start, length, with)) };
        var row = section.GetRows(context).Single(candidate => candidate.Payload is CollectionSource);

        section.Activate(row, context);

        Assert.Equal([SubOptionValue.With("c1")], Assert.IsType<MultiSelectValue>(source.Filters.Get(QueryFilterIds.Collection)).Values);
        Assert.Equal((11, 1, string.Empty), Assert.Single(edits));
    });

    private static SuggestionData Beaches() => new(
        [new TagSource("beach", 128), new TagSource("beach party", 14), new TagSource("sunset", 90)],
        [new CollectionSource("c1", "Beach trips", ["Beach trips"], 52), new CollectionSource("c2", "Cars", ["Cars"], 3)],
        [],
        []);

    private async Task<SuggestionDataCache> LoadedAsync(SuggestionData data)
    {
        sender.Next = data;
        await session.SetCurrentAsync(ChangingLibrary.Create());
        var cache = new SuggestionDataCache(sender, session, clock);
        await TestWait.UntilAsync(() => cache.Data != SuggestionData.Empty, () => "the suggestion data");
        Dispatcher.UIThread.RunJobs();
        return cache;
    }

    private sealed class DataSender : FakeSender
    {
        public SuggestionData Next { get; set; } = SuggestionData.Empty;

        protected override object? Handle(object request) => request is LoadSuggestionDataQuery ? Next : base.Handle(request);
    }
}
