using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Views.Search;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.CountFacets;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;

namespace MediaFileClassifier.Ui.Tests.Search.Filters;

/// <summary>
/// The counts beside the values of the Filters flyout (MFC-768).
/// </summary>
public sealed class FacetCountsTests
{
    private readonly Localizer localizer = TestLocalizer.EnUs();
    private readonly ManualClock clock = new();
    private readonly CountingSender sender = new();
    private readonly Types types = new();
    private readonly Albums albums = new();
    private readonly Labels labels = new();
    private readonly Located located = new();

    private SearchResultSource source = null!;
    private FilterBarViewModel bar = null!;

    [Fact]
    public Task AnOpenPanel_CountsOneOpenGroupAtATime() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        sender.Counts[Types.FilterId] = new() { ["Image"] = 3400, ["Video"] = 0 };

        Assert.Empty(sender.Requests);
        bar.Counts.SetOpen(true);
        await CountedAsync(1);

        Assert.Equal([FilterGroup.Media], sender.Requests.Single().Groups);
        Assert.Equal([Number(3400), "0"], Options(Types.FilterId).Select(option => option.Facet.Text));
        Assert.False(Options(Types.FilterId)[0].Facet.IsGrey);
        Assert.True(Options(Types.FilterId)[1].Facet.IsZero);
        Assert.Equal($"Image, {Number(3400)} items", Options(Types.FilterId)[0].AccessibleName);
        Assert.Equal("Video, no items", Options(Types.FilterId)[1].AccessibleName);

        // The answer is set first: opening the group asks for the count on the thread pool.
        sender.Counts[Located.FilterId] = new() { ["true"] = 610, ["false"] = 1 };
        bar.Groups.Single(group => group.Group == FilterGroup.Content).IsExpanded = true;
        await CountedAsync(2);

        Assert.Equal([FilterGroup.Content], sender.Requests[^1].Groups);
        var yesNo = Editor<YesNoFilterViewModel>(Located.FilterId);
        Assert.Equal("610", yesNo.YesCount.Text);
        Assert.Equal("Has location: Yes, 610 items", yesNo.YesName);
        Assert.Equal("Has location: No, 1 item", yesNo.NoName);
    });

    [Fact]
    public Task NewResults_GreyTheNumbers_UntilTheNewOnesArrive() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        sender.Counts[Types.FilterId] = new() { ["Image"] = 12, ["Video"] = 3 };
        bar.Counts.SetOpen(true);
        await CountedAsync(1);

        source.SetFilters(FilterState.Empty.Set(Albums.FilterId, new MultiSelectValue(["a"])));
        var image = Options(Types.FilterId)[0];
        await TestWait.UntilAsync(() => image.Facet.IsStale, () => "The number didn't turn grey");

        // The old number stays, and nothing is counted before the new results are there.
        Assert.Equal("12", image.Facet.Text);
        Assert.Single(sender.Requests);

        sender.Counts[Types.FilterId] = new() { ["Image"] = 5, ["Video"] = 0 };
        await source.CountAsync(CancellationToken.None);
        await TestWait.UntilAsync(() => image.Facet.Text == "5", () => image.Facet.Text);

        Assert.False(image.Facet.IsGrey);
    });

    [Fact]
    public Task ACutSearch_SaysAtLeast_AndGivesNoNumberForWhatItDidNotFind() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        sender.LimitReached = true;
        sender.Counts[Types.FilterId] = new() { ["Image"] = 187, ["Video"] = 0 };

        bar.Counts.SetOpen(true);
        await CountedAsync(1);

        var options = Options(Types.FilterId);
        Assert.Equal(["187+", string.Empty], options.Select(option => option.Facet.Text));
        Assert.Equal("At least 187. The search shows the best matches only.", options[0].Facet.ToolTip);
        Assert.Equal("Image, at least 187 items", options[0].AccessibleName);
        Assert.False(options[1].Facet.IsGrey);
        Assert.Equal("Video", options[1].AccessibleName);
    });

    [Fact]
    public Task CollectionsAndTags_AreCountedOnlyForTheValuesOnScreen() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        bar.Groups.Single(group => group.Group == FilterGroup.Media).IsExpanded = false;
        bar.Groups.Single(group => group.Group == FilterGroup.Places).IsExpanded = true;
        sender.Counts[Albums.FilterId] = new() { ["a+"] = 7, ["b"] = 2, ["a"] = 4 };

        bar.Counts.SetOpen(true);
        await CountedAsync(1);

        Assert.Equal(["a+", "b"], sender.Requests[0].Values[Albums.FilterId]);
        Assert.False(sender.Requests[0].Values.ContainsKey(Labels.FilterId));
        Assert.Equal(["7", "2"], Options(Albums.FilterId).Select(option => option.Facet.Text));

        // Without its sub-collections, the parent is counted on its own.
        Options(Albums.FilterId)[0].IncludeSubOptions = false;
        await TestWait.UntilAsync(() => Options(Albums.FilterId)[0].Facet.Text == "4", () => Options(Albums.FilterId)[0].Facet.Text);

        var tags = Editor<TagFilterViewModel>(Labels.FilterId);
        sender.Counts[Labels.FilterId] = new() { ["beach"] = 42 };
        tags.Query = "be";
        await TestWait.UntilAsync(
            () => tags.Suggestions.Count == 1 && tags.Suggestions[0].Facet.Text == "42",
            () => "The suggestion has no count");

        Assert.Equal(["beach"], sender.Requests[^1].Values[Labels.FilterId]);
        Assert.Equal("beach, 42 items", tags.Suggestions[0].AccessibleName);
    });

    [Fact]
    public Task ChangedItems_AreCountedAtMostEveryTwoSeconds() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        sender.Counts[Types.FilterId] = new() { ["Image"] = 1, ["Video"] = 1 };
        bar.Counts.SetOpen(true);
        await CountedAsync(1);

        bar.Counts.OnSourceChanged();
        await CountedAsync(2);
        Assert.False(Options(Types.FilterId)[0].Facet.IsStale);

        bar.Counts.OnSourceChanged();
        bar.Counts.OnSourceChanged();
        clock.Advance(FacetCountsLoader.RefreshInterval - TimeSpan.FromMilliseconds(1));
        Assert.Equal(2, sender.Requests.Count);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        await CountedAsync(3);
    });

    [Fact]
    public Task ChangedItems_DoNotStopASlowCount_AndTheOtherGroupsGetTheirTurn() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        bar.Groups.Single(group => group.Group == FilterGroup.Content).IsExpanded = true;
        var gate = sender.Gate = new TaskCompletionSource();
        bar.Counts.SetOpen(true);
        await TestWait.UntilAsync(() => sender.Requests.Count == 1, () => "Nothing was counted");

        bar.Counts.OnSourceChanged();
        sender.Gate = null;
        gate.SetResult();
        await CountedAsync(3);

        Assert.Equal(0, sender.Cancelled);
        Assert.Equal(
            [FilterGroup.Media, FilterGroup.Content, FilterGroup.Media],
            sender.Requests.Select(request => request.Groups.Single()));
    });

    [Fact]
    public Task ASlowFirstCount_SaysItIsLoading_AndClosingThePanelStopsIt() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        sender.Held = true;

        bar.Counts.SetOpen(true);
        await CountedAsync(1);
        var image = Options(Types.FilterId)[0];
        Assert.Equal(string.Empty, image.Facet.Text);

        clock.Advance(FacetCountsLoader.LoadingDelay);
        await TestWait.UntilAsync(() => image.Facet.Text == "…", () => image.Facet.Text);
        Assert.Equal("Image", image.AccessibleName);

        bar.Counts.SetOpen(false);
        await TestWait.UntilAsync(() => sender.Cancelled == 1, () => "The count went on");
    });

    [Fact]
    public Task AFailedCount_LeavesTheNumbersOut_AndIsNotTriedAgain() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        sender.Counts[Types.FilterId] = new() { ["Image"] = 12 };
        bar.Counts.SetOpen(true);
        await CountedAsync(1);
        sender.Fails = true;
        bar.Counts.OnSourceChanged();
        await CountedAsync(2);
        await TestWait.UntilAsync(() => Options(Types.FilterId)[0].Facet.Text.Length == 0, () => "The number stayed");

        bar.Counts.Update();

        Assert.Equal(2, sender.Requests.Count);
    });

    [Fact]
    public Task ThePanel_CountsWhileItIsShown_AndNamesItsValuesWithTheCounts() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        sender.Counts[Types.FilterId] = new() { ["Image"] = 12, ["Video"] = 0 };
        var view = new FilterPanelView();
        var window = new Window { Width = 500, Height = 800, Content = view };

        window.Show();

        // As in the flyout, the data context comes after the panel is shown.
        view.DataContext = bar;
        await TestWait.UntilAsync(() => Names(view).Contains("Image, 12 items"), () => string.Join("; ", Names(view)));
        Assert.Contains("Video, no items", Names(view));

        window.Close();
        await TestWait.UntilAsync(() => !bar.Counts.IsCounting, () => "The count went on");
        var asked = sender.Requests.Count;
        bar.Counts.OnSourceChanged();

        Assert.Equal(asked, sender.Requests.Count);
    });

    [Theory]
    [InlineData(99_999, false)]
    [InlineData(99_999, true)]
    [InlineData(120_400, false)]
    [InlineData(120_400, true)]
    public void LargeNumbers_AreShortenedInSwitchesOnly(int count, bool compact)
    {
        var facet = new FacetCountViewModel(localizer, compact);

        facet.Show(new FacetCounts("x", new Dictionary<string, int> { ["v"] = count }), "v");

        Assert.Equal(compact && count >= 100_000 ? "120K" : Number(count), facet.Text);
    }

    private static List<string?> Names(FilterPanelView view) =>
        [.. view.GetVisualDescendants().OfType<CheckBox>().Select(AutomationProperties.GetName)];

    private static string Number(int value) => value.ToString("N0", CultureInfo.CurrentCulture);

    private async Task CreateAsync()
    {
        var registry = new FilterRegistry([types, albums, labels, located]);
        var browse = new LibraryItemsSource(sender, new FakeBrowserSession(open: false), clock);
        source = new SearchResultSource(browse, sender, registry);
        bar = new FilterBarViewModel(source, registry, localizer, browse: browse, clock: clock);
        await bar.OptionsLoaded;
        foreach (var group in bar.Groups)
        {
            group.IsExpanded = group.Group == FilterGroup.Media;
        }

        await source.CountAsync(CancellationToken.None);
    }

    private Task CountedAsync(int requests) =>
        TestWait.UntilAsync(
            () => sender.Requests.Count >= requests && (sender.Held || !bar.Counts.IsCounting),
            () => $"{sender.Requests.Count} counts asked");

    private T Editor<T>(string id)
        where T : FilterEditorViewModel =>
        Assert.IsType<T>(bar.Editors.Single(editor => editor.Id == id));

    private IReadOnlyList<FilterOptionViewModel> Options(string id) => Editor<MultiSelectFilterViewModel>(id).Options;

    private sealed class CountingSender : FakeSender
    {
        public List<CountFacetsQuery> Requests { get; } = [];

        public Dictionary<string, Dictionary<string, int>> Counts { get; } = [];

        public bool LimitReached { get; set; }

        public bool Held { get; set; }

        public bool Fails { get; set; }

        public TaskCompletionSource? Gate { get; set; }

        public int Cancelled { get; private set; }

        public override async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is not CountFacetsQuery query)
            {
                return await base.Send(request, cancellationToken);
            }

            Requests.Add(query);
            if (Gate is { } gate)
            {
                try
                {
                    await gate.Task.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    Cancelled++;
                    throw;
                }
            }

            if (Held)
            {
                try
                {
                    await new TaskCompletionSource().Task.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    Cancelled++;
                    throw;
                }
            }

            if (Fails)
            {
                throw new InvalidOperationException("No counts");
            }

            var filters = Counts.ToDictionary(
                pair => pair.Key,
                pair => new FacetCounts(pair.Key, new Dictionary<string, int>(pair.Value), LimitReached));
            return (TResponse)(object)new FacetCountResults(filters);
        }

        protected override object? Handle(object request) => request is SearchMediaQuery
            ? new MediaSearchResults([], 0, [], SearchMode.Keyword, SemanticSearchStatus.Used)
            : base.Handle(request);
    }

    private sealed class Types : FilterDefinition<MultiSelectValue>, IListFacet
    {
        public const string FilterId = "media-type";

        public override string Id => FilterId;

        public override string DisplayNameKey => "Filter_MediaType";

        public override int Order => 100;

        public override FilterGroup Group => FilterGroup.Media;

        public override FilterValueKind Kind => FilterValueKind.MultiSelect;

        public ValueTask<IReadOnlyList<FilterOption>> GetOptionsAsync(string? prefix, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<FilterOption>>([new FilterOption("Image", DisplayName: "Image"), new FilterOption("Video", DisplayName: "Video")]);

        protected override string? ToSql(MultiSelectValue value, IFilterSql sql) => "1";
    }

    private sealed class Albums : FilterDefinition<MultiSelectValue>, IListFacet, IItemsFacet
    {
        public const string FilterId = "collection";

        public override string Id => FilterId;

        public override string DisplayNameKey => "Filter_Collection";

        public override int Order => 200;

        public override FilterGroup Group => FilterGroup.Places;

        public override FilterValueKind Kind => FilterValueKind.MultiSelect;

        public ValueTask<IReadOnlyList<FilterOption>> GetOptionsAsync(string? prefix, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<FilterOption>>(
                [new FilterOption("a", DisplayName: "Wedding", HasChildren: true), new FilterOption("b", DisplayName: "Archive")]);

        public string ToItemsSql(IReadOnlyList<string> values, IFilterSql sql) => "1";

        protected override string? ToSql(MultiSelectValue value, IFilterSql sql) => "1";
    }

    private sealed class Labels : FilterDefinition<IncludeExcludeValue>, IListFacet, IItemsFacet
    {
        public const string FilterId = "tags";

        public override string Id => FilterId;

        public override string DisplayNameKey => "Filter_Tags";

        public override int Order => 300;

        public override FilterGroup Group => FilterGroup.Places;

        public override FilterValueKind Kind => FilterValueKind.IncludeExclude;

        public ValueTask<IReadOnlyList<FilterOption>> GetOptionsAsync(string? prefix, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<FilterOption>>(prefix is null ? [] : [new FilterOption("beach", DisplayName: "beach")]);

        public string ToItemsSql(IReadOnlyList<string> values, IFilterSql sql) => "1";

        protected override string? ToSql(IncludeExcludeValue value, IFilterSql sql) => "1";
    }

    private sealed class Located : FilterDefinition<BooleanValue>, IYesNoFacet
    {
        public const string FilterId = "has-location";

        public override string Id => FilterId;

        public override string DisplayNameKey => "Filter_HasLocation";

        public override int Order => 400;

        public override FilterGroup Group => FilterGroup.Content;

        public override FilterValueKind Kind => FilterValueKind.Boolean;

        protected override string? ToSql(BooleanValue value, IFilterSql sql) => "1";
    }
}
