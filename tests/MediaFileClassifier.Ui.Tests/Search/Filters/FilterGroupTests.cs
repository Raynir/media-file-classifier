using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Tests.Search.Filters;

/// <summary>
/// The groups of the Filters flyout and the Any / Yes / No switch (D1192, D1193).
/// </summary>
public sealed class FilterGroupTests
{
    private static readonly IFilterDefinition Fact1 = new Fact("fact", 710, FilterGroup.Content);
    private static readonly IFilterDefinition Noted = new NotedFact("noted", 720);
    private static readonly IFilterDefinition Switch = new TickBox("switch");

    private readonly Localizer localizer = TestLocalizer.EnUs();

    [Fact]
    public Task Filters_AreInTheirGroups_InOrder_AndAGroupWithoutAFilterIsLeftOut() => TestApp.RunAsync(() =>
    {
        var bar = Create(out _, null, Switch, Noted, Fact1);

        Assert.Equal([FilterGroup.Content, FilterGroup.Status], bar.Groups.Select(group => group.Group));
        Assert.Equal(["fact", "noted"], bar.Groups[0].Editors.Select(editor => editor.Id));
        Assert.Equal(["switch"], bar.Groups[1].Editors.Select(editor => editor.Id));
    });

    [Fact]
    public Task AGroup_CountsTheFiltersSetInIt_AndSaysSoInItsName() => TestApp.RunAsync(() =>
    {
        var bar = Create(out var source, null, Noted, Fact1, Switch);

        source.SetFilters(FilterState.Empty.Set("fact", new BooleanValue(false)).Set("noted", new BooleanValue(true)));
        Pump.Until(() => bar.Groups[0].SetCount == 2);

        Assert.True(bar.Groups[0].HasSet);
        Assert.Equal(0, bar.Groups[1].SetCount);
        Assert.Equal("Content, 2 filters set, expanded", bar.Groups[0].AccessibleName);
        Assert.Equal("Status, 0 filters set, collapsed", bar.Groups[1].AccessibleName);
    });

    [Fact]
    public Task AGroupWithOneFilterSet_SaysFilter_NotFilters() => TestApp.RunAsync(() =>
    {
        var bar = Create(out var source, null, Fact1);

        source.SetFilters(FilterState.Empty.Set("fact", new BooleanValue(true)));
        Pump.Until(() => bar.Groups[0].SetCount == 1);

        Assert.Equal("Content, 1 filter set, expanded", bar.Groups[0].AccessibleName);
    });

    [Fact]
    public Task TheGroupsLeftOpen_AreRemembered() => TestApp.RunAsync(() =>
    {
        var settings = new InMemorySettingsStore();
        var bar = Create(out _, settings, Fact1, Switch);
        Assert.Equal([true, false], bar.Groups.Select(group => group.IsExpanded));

        bar.Groups[0].IsExpanded = false;
        bar.Groups[1].IsExpanded = true;

        Assert.Equal([false, true], Create(out _, settings, Fact1, Switch).Groups.Select(group => group.IsExpanded));
    });

    [Theory]
    [InlineData(null, "Any")]
    [InlineData(true, "Yes")]
    [InlineData(false, "No")]
    public Task ASwitch_SetsAndShowsEachPosition(bool? position, string shown) => TestApp.RunAsync(() =>
    {
        var bar = Create(out var source, null, Fact1);
        var editor = Assert.IsType<YesNoFilterViewModel>(Assert.Single(bar.Editors));
        editor.IsYes = true;

        editor.IsAny = shown == "Any";
        editor.IsYes = shown == "Yes";
        editor.IsNo = shown == "No";

        Assert.Equal(position is { } value ? new BooleanValue(value) : null, source.Filters.Get("fact"));
        Pump.Until(() => bar.Chips.Count == (position is null ? 0 : 1));
        Assert.Equal(position is null ? [] : [$"!Filter_Test_fact!: {shown}"], bar.Chips.Select(chip => chip.Text));
    });

    [Fact]
    public void ASwitch_MovesOnePlaceAtATime_AndStopsAtItsEnds()
    {
        var editor = new YesNoFilterViewModel(Fact1, localizer);
        var places = new List<FilterValue?>();

        foreach (var delta in new[] { -1, 1, 1, 1, -1 })
        {
            editor.Move(delta);
            places.Add(editor.Value);
        }

        Assert.Equal([null, new BooleanValue(true), new BooleanValue(false), new BooleanValue(false), new BooleanValue(true)], places);
    }

    [Fact]
    public void TheNoteUnderASwitch_ShowsOnlyAtNo()
    {
        var editor = new YesNoFilterViewModel(Noted, localizer);
        var shown = new List<bool>();

        foreach (var value in new FilterValue?[] { null, new BooleanValue(true), new BooleanValue(false) })
        {
            editor.Load(value);
            shown.Add(editor.ShowsNoNote);
        }

        Assert.Equal([false, false, true], shown);
        Assert.Equal("Includes items not analyzed yet.", editor.NoNote);
    }

    [Fact]
    public void ASwitchThatIsNotAFact_StaysATickBox() =>
        Assert.IsType<BooleanFilterViewModel>(FilterEditorFactory.Create(Switch, localizer));

    [Fact]
    public Task ClearAll_AlsoEmptiesWhatWasTypedAndNotApplied() => TestApp.RunAsync(() =>
    {
        var bar = Create(out _, null, TestFilters.Megapixels);
        var range = Assert.IsType<RangeFilterViewModel>(Assert.Single(bar.Editors));
        range.MinText = "abc";
        range.Apply();

        bar.ClearAll();

        Assert.Equal(string.Empty, range.MinText);
        Assert.False(range.HasError);
    });

    [Fact]
    public Task FiltersSetFromOutside_DropWhatWasTypedAndNotApplied() => TestApp.RunAsync(() =>
    {
        var bar = Create(out var source, null, TestFilters.Megapixels, Fact1);
        var range = Assert.Single(bar.Editors.OfType<RangeFilterViewModel>());
        range.MinText = "abc";
        range.Apply();

        // The panel's own switch leaves the text alone.
        Assert.Single(bar.Editors.OfType<YesNoFilterViewModel>()).IsYes = true;
        Pump.Until(() => bar.ActiveCount == 1);
        Assert.Equal("abc", range.MinText);

        source.SetFilters(FilterState.Empty);
        Pump.Until(() => bar.ActiveCount == 0);

        Assert.Equal(string.Empty, range.MinText);
        Assert.False(range.HasError);
    });

    private FilterBarViewModel Create(out SearchResultSource source, InMemorySettingsStore? settings, params IFilterDefinition[] filters)
    {
        var sender = new FakeSender();
        var registry = new FilterRegistry(filters);
        source = new SearchResultSource(new LibraryItemsSource(sender, new FakeBrowserSession(open: false), new ManualClock()), sender, registry);
        return new FilterBarViewModel(source, registry, localizer, settings: settings, clock: new ManualClock());
    }

    internal class Fact(string id, int order, FilterGroup group) : FilterDefinition<BooleanValue>
    {
        public override string Id => id;

        public override string DisplayNameKey => "Filter_Test_" + id;

        public override int Order => order;

        public override FilterGroup Group => group;

        public override FilterValueKind Kind => FilterValueKind.Boolean;

        protected override string? ToSql(BooleanValue value, IFilterSql sql) => "1";
    }

    private sealed class NotedFact(string id, int order) : Fact(id, order, FilterGroup.Content), IFilterNoNote
    {
        public string NoNoteKey => "Filter_IncludesNotAnalyzed";
    }

    internal sealed class TickBox(string id) : Fact(id, 550, FilterGroup.Status), ITickBoxFilter;
}
