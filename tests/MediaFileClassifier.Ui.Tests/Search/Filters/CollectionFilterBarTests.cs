#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Tests.Search.Filters;

/// <summary>
/// The Collection group of the Filters flyout (E11-S02-T05, D700): counts, a search box, a chip per ticked collection,
/// deleted collections dropping out silently, and the group hidden inside an opened collection.
/// </summary>
public sealed class CollectionFilterBarTests
{
    private readonly Localizer localizer = TestLocalizer.EnUs();

    [Fact]
    public Task Options_ShowCounts_AndTheSearchBoxOnlyForALongList() => TestApp.RunAsync(() =>
    {
        var collections = new TestCollections(("a", "Wedding", 12), ("b", "Archive", 0));
        var bar = Create(collections, out _, out _);
        Pump.Until(() => bar.OptionsLoaded.IsCompleted);

        var editor = Assert.IsType<MultiSelectFilterViewModel>(bar.Editors.Single());
        Assert.Equal(["Wedding", "Archive"], editor.Options.Select(option => option.Text));
        Assert.Equal(["12", "0"], editor.Options.Select(option => option.CountText));
        Assert.False(editor.HasSearch);

        collections.Set([.. Enumerable.Range(0, 9).Select(number => ($"id{number}", $"Album {number}", number))]);
        bar.ReloadEntityOptions();
        Pump.Until(() => bar.OptionsLoaded.IsCompleted && editor.Options.Count == 9);

        Assert.True(editor.HasSearch);
        editor.Search = "album 3";
        Assert.Equal(["Album 3"], editor.VisibleOptions.Select(option => option.Text));
        editor.Search = "zzz";
        Assert.True(editor.HasNoMatch);
    });

    [Fact]
    public Task EachTickedCollection_GetsItsOwnChip_AndRemovingOneKeepsTheOthers() => TestApp.RunAsync(() =>
    {
        var bar = Create(new TestCollections(("a", "Wedding", 1), ("b", "Archive", 2), ("c", "Trip", 3)), out var source, out _);
        Pump.Until(() => bar.OptionsLoaded.IsCompleted);

        source.SetFilters(FilterState.Empty.Set(TestCollections.FilterId, new MultiSelectValue(["a", "b"])));

        Pump.Until(() => bar.Chips.Count == 2);
        Assert.Equal(["Collection: Wedding", "Collection: Archive"], bar.Chips.Select(chip => chip.Text));

        bar.Chips[0].RemoveCommand.Execute(null);

        Pump.Until(() => bar.Chips.Count == 1);
        Assert.Equal("Collection: Archive", bar.Chips.Single().Text);
        Assert.Equal(["b"], Assert.IsType<MultiSelectValue>(source.Filters.Get(TestCollections.FilterId)).Values);

        bar.Chips[0].RemoveCommand.Execute(null);

        Pump.Until(() => bar.Chips.Count == 0);
        Assert.Null(source.Filters.Get(TestCollections.FilterId));
    });

    [Fact]
    public Task ADeletedCollection_DropsOutOfTheFilterSilently_WhenTheListReloads() => TestApp.RunAsync(() =>
    {
        var collections = new TestCollections(("a", "Wedding", 1), ("b", "Archive", 2));
        var bar = Create(collections, out var source, out _);
        Pump.Until(() => bar.OptionsLoaded.IsCompleted);
        source.SetFilters(FilterState.Empty.Set(TestCollections.FilterId, new MultiSelectValue(["a", "b"])));
        Pump.Until(() => bar.Chips.Count == 2);

        collections.Set([("b", "Archive", 2)]);
        bar.ReloadEntityOptions();

        Pump.Until(() => bar.OptionsLoaded.IsCompleted && bar.Chips.Count == 1);
        Assert.Equal(["b"], Assert.IsType<MultiSelectValue>(source.Filters.Get(TestCollections.FilterId)).Values);

        collections.Set([]);
        bar.ReloadEntityOptions();

        Pump.Until(() => bar.OptionsLoaded.IsCompleted && bar.Chips.Count == 0);
        Assert.Null(source.Filters.Get(TestCollections.FilterId));
    });

    [Fact]
    public Task ARenamedCollection_ShowsItsNewNameOnTheChip() => TestApp.RunAsync(() =>
    {
        var collections = new TestCollections(("a", "Wedding", 1));
        var bar = Create(collections, out var source, out _);
        Pump.Until(() => bar.OptionsLoaded.IsCompleted);
        source.SetFilters(FilterState.Empty.Set(TestCollections.FilterId, new MultiSelectValue(["a"])));
        Pump.Until(() => bar.Chips.Count == 1);

        collections.Set([("a", "Marriage", 1)]);
        bar.ReloadEntityOptions();

        Pump.Until(() => bar.OptionsLoaded.IsCompleted && bar.Chips.Single().Text == "Collection: Marriage");
    });

    [Fact]
    public Task InsideAnOpenedCollection_TheGroupIsHidden_AndItsValueIsDropped() => TestApp.RunAsync(() =>
    {
        var bar = Create(new TestCollections(("a", "Wedding", 1)), out var source, out var browse);
        Pump.Until(() => bar.OptionsLoaded.IsCompleted);
        source.SetFilters(FilterState.Empty.Set(TestCollections.FilterId, new MultiSelectValue(["a"])));
        Pump.Until(() => bar.Chips.Count == 1);

        browse.Scope = new CollectionScope(Id<Domain.Collections.Collection>.New());

        Pump.Until(() => bar.Editors.Count == 0);
        Assert.Null(source.Filters.Get(TestCollections.FilterId));
        Assert.Empty(bar.Chips);

        browse.Scope = BrowseScope.All;

        Pump.Until(() => bar.Editors.Count == 1);
    });

    [Fact]
    public Task AParent_HasAPlusSubsToggle_OnByDefault_AndTheChipSaysWhichWayItWasTicked() => TestApp.RunAsync(() =>
    {
        var collections = new TestCollections(("trips", "Trips", 3), ("italy", "Italy", 2), ("wedding", "Wedding", 1)) { Parents = { "trips" } };
        var bar = Create(collections, out var source, out _);
        Pump.Until(() => bar.OptionsLoaded.IsCompleted);
        var editor = Assert.IsType<MultiSelectFilterViewModel>(bar.Editors.Single());
        var trips = editor.Options.Single(option => option.Value == "trips");
        Assert.True(trips.OffersSubOptions);
        Assert.True(trips.IncludeSubOptions);
        Assert.False(editor.Options.Single(option => option.Value == "wedding").OffersSubOptions);

        // Ticked with its sub-collections (on): the value is the ID and a plus, a leaf stays plain.
        trips.IsChecked = true;
        editor.Options.Single(option => option.Value == "wedding").IsChecked = true;

        Pump.Until(() => bar.Chips.Count == 2);
        Assert.Equal(["trips+", "wedding"], Assert.IsType<MultiSelectValue>(source.Filters.Get(TestCollections.FilterId)).Values);
        Assert.Equal(["Collection: Trips + sub-collections", "Collection: Wedding"], bar.Chips.Select(chip => chip.Text));

        // Off: only its own items.
        trips.IncludeSubOptions = false;

        Pump.Until(() => bar.Chips[0].Text == "Collection: Trips");
        Assert.Equal(["trips", "wedding"], Assert.IsType<MultiSelectValue>(source.Filters.Get(TestCollections.FilterId)).Values);

        // A stored value with the plus is read back and survives the list reloading.
        source.SetFilters(FilterState.Empty.Set(TestCollections.FilterId, new MultiSelectValue(["trips+"])));
        bar.ReloadEntityOptions();
        Pump.Until(() => bar.OptionsLoaded.IsCompleted && bar.Chips.Single().Text == "Collection: Trips + sub-collections");
        Assert.Equal(["trips+"], Assert.IsType<MultiSelectValue>(source.Filters.Get(TestCollections.FilterId)).Values);

        // Removing the chip takes the filter off.
        bar.Chips[0].RemoveCommand.Execute(null);
        Pump.Until(() => bar.Chips.Count == 0);
        Assert.Null(source.Filters.Get(TestCollections.FilterId));
    });

    private FilterBarViewModel Create(TestCollections collections, out SearchResultSource source, out LibraryItemsSource browse)
    {
        var sender = new FakeSender();
        var registry = new FilterRegistry([collections]);
        browse = new LibraryItemsSource(sender, new FakeBrowserSession(open: false), TimeProvider.System);
        source = new SearchResultSource(browse, sender, registry);
        return new FilterBarViewModel(source, registry, localizer, browse: browse);
    }

    private sealed class TestCollections : FilterDefinition<MultiSelectValue>, IFilterOptions
    {
        public const string FilterId = "collection";

        private (string Id, string Name, int Count)[] options;

        public TestCollections(params (string Id, string Name, int Count)[] options) => this.options = options;

        public override string Id => FilterId;

        public override string DisplayNameKey => "Filter_Collection";

        public override int Order => 650;

        public override FilterValueKind Kind => FilterValueKind.MultiSelect;

        public bool ValuesAreEntities => true;

        public HashSet<string> Parents { get; } = [];

        public void Set((string Id, string Name, int Count)[] value) => options = value;

        public ValueTask<IReadOnlyList<FilterOption>> GetOptionsAsync(string? prefix, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<FilterOption>>([.. options.Select(option => new FilterOption(option.Id, DisplayName: option.Name, Count: option.Count, HasChildren: Parents.Contains(option.Id)))]);

        protected override string? ToSql(MultiSelectValue value, IFilterSql sql) => "1";
    }
}
