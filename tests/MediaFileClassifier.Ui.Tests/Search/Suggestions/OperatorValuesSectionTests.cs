using Avalonia.Threading;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.Ui.Search.Suggestions;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.UseCases.Search.Suggestions;
using MediaFileClassifier.UseCases.Search.Suggestions.LoadSuggestionData;

namespace MediaFileClassifier.Ui.Tests.Search.Suggestions;

/// <summary>
/// The operator values of the search popup (E09-S07-T03, D775): where the caret has to be, what each operator offers,
/// and how choosing a value completes the text.
/// </summary>
public sealed class OperatorValuesSectionTests
{
    private readonly Localizer localizer = TestLocalizer.EnUs();
    private readonly ManualClock clock = new();
    private readonly DataSender sender = new();
    private readonly FakeBrowserSession session = new(open: false);

    [Theory]
    [InlineData("tag:", 4, "tag", "")]
    [InlineData("sunset tag:be", 13, "tag", "be")]
    [InlineData("-tag:be", 7, "tag", "be")]
    [InlineData("tag:\"beach pa", 13, "tag", "beach pa")]
    [InlineData("type:vi", 7, "type", "vi")]
    [InlineData("ext:j", 5, "format", "j")]
    [InlineData("tag:be", 5, "tag", "b")]
    public void Find_TheCaretInAnOperatorsValue_GivesItsFieldAndPrefix(string text, int caret, string field, string prefix)
    {
        var value = OperatorValue.Find(text, caret);

        Assert.NotNull(value);
        Assert.Equal(field, MediaFileClassifier.UseCases.Search.Query.QueryFields.NameOf(value.Value.Field));
        Assert.Equal(prefix, value.Value.Prefix);
    }

    [Theory]
    [InlineData("tag", 3)]
    [InlineData("tag: be", 7)]
    [InlineData("after:2023", 10)]
    [InlineData("ocr:be", 6)]
    [InlineData("nope:be", 7)]
    [InlineData("be", 2)]
    [InlineData("xtag:be", 7)]
    public void Find_AnythingElse_GivesNothing(string text, int caret) => Assert.Null(OperatorValue.Find(text, caret));

    [Fact]
    public Task Tags_AreOfferedByPrefix_WithCountsAndTheOperatorsNameInTheHeader() => TestApp.RunAsync(async () =>
    {
        using var cache = await LoadedAsync();
        var section = new OperatorValuesSection(cache, localizer);

        var rows = section.GetRows(new SearchPopupContext("sunset tag:be", 13));

        Assert.Equal(["beach", "beach party"], rows.Select(row => row.Text));
        Assert.Equal(["128", "14"], rows.Select(row => row.Trailing));
        Assert.Equal("Values for tag:", section.Header);
    });

    [Fact]
    public Task AnEmptyValue_OffersEightAtMost_AndAValueUsedByTheSameOperatorIsLeftOut() => TestApp.RunAsync(async () =>
    {
        using var cache = await LoadedAsync();
        var section = new OperatorValuesSection(cache, localizer);

        Assert.Equal(["beach", "beach party", "sunset"], section.GetRows(new SearchPopupContext("tag:", 4)).Select(row => row.Text));
        Assert.Equal(["beach party", "sunset"], section.GetRows(new SearchPopupContext("tag:beach tag:", 14)).Select(row => row.Text));
    });

    [Theory]
    [InlineData("type:", 5, new[] { "image", "video" })]
    [InlineData("favorite:", 9, new[] { "yes", "no" })]
    [InlineData("format:", 7, new[] { "jpg", "mp4" })]
    [InlineData("folder:t", 8, new[] { "Trips" })]
    [InlineData("collection:b", 12, new[] { "Trips › Beach" })]
    public Task EachOperator_OffersItsOwnValues(string text, int caret, string[] expected) => TestApp.RunAsync(async () =>
    {
        using var cache = await LoadedAsync();
        var section = new OperatorValuesSection(cache, localizer);

        Assert.Equal(expected, section.GetRows(new SearchPopupContext(text, caret)).Select(row => row.Text));
    });

    [Theory]
    [InlineData("sunset tag:be", 13, "sunset tag:beach ")]
    [InlineData("tag:be later", 6, "tag:beach later")]
    [InlineData("tag:be", 5, "tag:beach ")]
    public Task ChoosingAValue_CompletesTheText_WithASpaceAfterIt(string text, int caret, string expected) => TestApp.RunAsync(async () =>
    {
        using var cache = await LoadedAsync();
        var section = new OperatorValuesSection(cache, localizer);
        var box = text;
        var context = new SearchPopupContext(text, caret) { ReplaceText = (start, length, with) => box = text[..start] + with + text[(start + length)..] };

        var after = section.Activate(section.GetRows(context)[0], context);

        Assert.Equal(SearchPopupAfter.Close, after);
        Assert.Equal(expected, box);
    });

    [Fact]
    public Task AValueWithSpaces_IsQuoted() => TestApp.RunAsync(async () =>
    {
        using var cache = await LoadedAsync();
        var section = new OperatorValuesSection(cache, localizer);
        var box = string.Empty;
        const string Text = "tag:\"beach p";
        var context = new SearchPopupContext(Text, Text.Length) { ReplaceText = (start, length, with) => box = Text[..start] + with + Text[(start + length)..] };

        section.Activate(section.GetRows(context)[0], context);

        Assert.Equal("tag:\"beach party\" ", box);
    });

    [Fact]
    public Task FilterBy_StaysQuietInAnOperatorsValue() => TestApp.RunAsync(async () =>
    {
        using var cache = await LoadedAsync();
        var filterBy = new FilterBySection(cache, new MediaFileClassifier.UseCases.Search.SearchResults.SearchResultSource(
            new MediaFileClassifier.UseCases.Browsing.LibraryItems.LibraryItemsSource(sender, new FakeBrowserSession(open: false), clock), sender), localizer);

        Assert.Empty(filterBy.GetRows(new SearchPopupContext("tag:be", 6)));
        Assert.NotEmpty(filterBy.GetRows(new SearchPopupContext("be", 2)));
    });

    private async Task<SuggestionDataCache> LoadedAsync()
    {
        sender.Next = new SuggestionData(
            [new TagSource("beach", 128), new TagSource("beach party", 14), new TagSource("sunset", 90)],
            [new CollectionSource("c1", "Beach", ["Trips", "Beach"], 5), new CollectionSource("c2", "Cars", ["Cars"], 3)],
            [new FolderSource("f1", "Trips", "D:\\Media\\Trips"), new FolderSource("f2", "Pets", "D:\\Media\\Pets")],
            ["jpg", "mp4"]);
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
