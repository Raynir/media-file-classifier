using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess;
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
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Search.Filters;

/// <summary>
/// The controls, chips and counts of the "My fields" group (MFC-521), over the filters the app builds for custom fields.
/// </summary>
public sealed class CustomFieldFilterUiTests
{
    private const string None = ICustomFieldFilter.NoValue;

    private readonly Localizer localizer = TestLocalizer.EnUs();
    private readonly ManualClock clock = new();
    private readonly CountingSender sender = new();
    private readonly FilterRegistry registry = new([TestFilters.Kinds]);
    private readonly ICustomFieldFilterFactory factory;
    private readonly CustomFieldDefinition choice = Field("Event", CustomFieldType.Choice, null, "Wedding", "Birthday");
    private readonly CustomFieldDefinition rating = Field("Rating", CustomFieldType.Rating);
    private readonly CustomFieldDefinition number = Field("Distance", CustomFieldType.Number, "km");
    private readonly CustomFieldDefinition date = Field("Taken over on", CustomFieldType.Date);
    private readonly CustomFieldDefinition text = Field("Source", CustomFieldType.Text);

    private SearchResultSource source = null!;
    private FilterBarViewModel bar = null!;

    public CustomFieldFilterUiTests() => factory = new ServiceCollection()
        .AddSingleton<TimeProvider>(clock)
        .AddDataAccess()
        .BuildServiceProvider()
        .GetRequiredService<ICustomFieldFilterFactory>();

    [Fact]
    public Task TheGroupComesLast_WithAControlForEachField_InTheirOrder() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();

        var group = bar.Groups[^1];
        Assert.Equal("My fields", group.Title);
        Assert.Equal(["Event", "Rating", "Distance", "Taken over on", "Source"], group.Editors.Select(editor => editor.Title));
        Assert.Collection(
            group.Editors,
            editor => Assert.IsType<MultiSelectFilterViewModel>(editor),
            editor => Assert.IsType<SingleSelectFilterViewModel>(editor),
            editor => Assert.IsType<RangeFilterViewModel>(editor),
            editor => Assert.IsType<DateRangeFilterViewModel>(editor),
            editor => Assert.IsType<TextFilterViewModel>(editor));
    });

    [Fact]
    public Task Choices_AreTickedByName_AndTheChipKeepsTheFieldsOrder() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        var editor = Editor<MultiSelectFilterViewModel>(choice);

        Assert.Equal(["Wedding", "Birthday", "No value"], editor.Options.Select(option => option.Text));
        Assert.Equal("Event: No value", editor.Options[2].AccessibleName);
        Assert.Equal("Event filter", editor.ListName);
        Assert.False(editor.HasSearch);

        editor.Options[1].IsChecked = true;
        editor.Options[0].IsChecked = true;
        Assert.Equal(new MultiSelectValue([Id(choice, 0), Id(choice, 1)]), Filter(choice));
        await ChipAsync("Event: Wedding, Birthday");

        editor.Options[1].IsChecked = false;
        editor.Options[0].IsChecked = false;
        editor.Options[2].IsChecked = true;
        Assert.Equal(new MultiSelectValue([None]), Filter(choice));
        await ChipAsync("Event: No value");
    });

    [Theory]
    [InlineData(10, false)]
    [InlineData(11, true)]
    public Task ChoicesGetASearchBox_AboveTen(int count, bool expected) => TestApp.RunAsync(async () =>
    {
        var many = Field("Event", CustomFieldType.Choice, null, [.. Enumerable.Range(1, count).Select(index => $"Choice {index}")]);
        await CreateAsync(many);

        var editor = Editor<MultiSelectFilterViewModel>(many);
        Assert.Equal(expected, editor.HasSearch);
        Assert.Equal("Search choices…", editor.SearchPrompt);
    });

    [Fact]
    public Task Rating_IsOneChoiceOfADropDown() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        var editor = Editor<SingleSelectFilterViewModel>(rating);

        Assert.Equal(["Any", "1 star and up", "2 stars and up", "3 stars and up", "4 stars and up", "5 stars", "No rating"], editor.Options.Select(option => option.Text));
        Assert.Equal("Rating at least", editor.BoxName);
        Assert.Same(editor.Options[0], editor.Selected);

        editor.Selected = editor.Options[3];
        Assert.Equal(new MultiSelectValue(["3"]), Filter(rating));
        await ChipAsync("Rating: 3 stars and up");

        editor.Selected = editor.Options[6];
        Assert.Equal(new MultiSelectValue([None]), Filter(rating));
        await ChipAsync("Rating: No rating");

        editor.Selected = null!;
        Assert.Equal(new MultiSelectValue([None]), Filter(rating));

        editor.Selected = editor.Options[0];
        Assert.Null(Filter(rating));
    });

    [Theory]
    [InlineData("5", "20", false, "5 – 20 km")]
    [InlineData("-1.234567", "", false, "over -1.234567 km")]
    [InlineData("", "20", true, "up to 20 km, No value")]
    [InlineData("", "", true, "No value")]
    public Task Number_TakesARangeAndNoValue(string min, string max, bool none, string chip) => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        var editor = Editor<RangeFilterViewModel>(number);
        Assert.Equal("km", editor.Unit);

        // The boxes and chips use the system's decimal separator.
        var separator = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
        min = min.Replace(".", separator, StringComparison.Ordinal);
        chip = chip.Replace(".", separator, StringComparison.Ordinal);
        Assert.False(editor.HasPresets);

        editor.MinText = min;
        editor.MaxText = max;
        editor.Apply();
        editor.NoValue!.IsChecked = none;

        double? Read(string typed) => typed.Length == 0 ? null : double.Parse(typed, CultureInfo.CurrentCulture);
        Assert.Equal(new RangeValue(Read(min), Read(max)) { OrNone = none }, Filter(number));
        await ChipAsync("Distance: " + chip);

        // Set from outside, the control shows the same again.
        var set = source.Filters;
        source.SetFilters(FilterState.Empty);
        await TestWait.UntilAsync(() => editor.Value is null, () => "The control kept its value");
        Assert.Equal((string.Empty, string.Empty, false), (editor.MinText, editor.MaxText, editor.NoValue.IsChecked));
        source.SetFilters(set);
        await TestWait.UntilAsync(() => editor.Value is not null, () => "The control didn't take the value");
        Assert.Equal((min, max, none), (editor.MinText, editor.MaxText, editor.NoValue.IsChecked));
    });

    [Fact]
    public Task Number_NoValueStays_WhenTheRangeChanges() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        var editor = Editor<RangeFilterViewModel>(number);
        editor.NoValue!.IsChecked = true;

        editor.MinText = "5";
        editor.Apply();
        Assert.Equal(new RangeValue(5, null) { OrNone = true }, Filter(number));

        editor.MinText = string.Empty;
        editor.Apply();
        Assert.Equal(new RangeValue(null, null) { OrNone = true }, Filter(number));

        editor.NoValue.IsChecked = false;
        Assert.Null(Filter(number));
    });

    [Fact]
    public Task Date_TakesAPresetOrDays_AndNoValue() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        var editor = Editor<DateRangeFilterViewModel>(date);

        editor.SelectedPreset = editor.Presets.Single(preset => preset.Text == "Last year");
        await ChipAsync("Taken over on: Last year");

        editor.NoValue!.IsChecked = true;
        await ChipAsync("Taken over on: Last year, No value");
        Assert.True(Assert.IsType<DateRangeValue>(Filter(date)).OrNone);

        editor.SelectedPreset = editor.Presets[0];
        Assert.Equal(new DateRangeValue(null, null, null) { OrNone = true }, Filter(date));
        await ChipAsync("Taken over on: No value");

        // "No value" alone isn't a range of one's own.
        editor.Load(Filter(date));
        Assert.Same(editor.Presets[0], editor.SelectedPreset);
        Assert.True(editor.NoValue.IsChecked);
    });

    [Fact]
    public Task Text_AppliesAfterAPause_OnEnterAndOnLeaving() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        var editor = Editor<TextFilterViewModel>(text);
        Assert.Equal("Source contains", editor.BoxName);

        editor.Text = "Anna ";
        Assert.Null(Filter(text));
        clock.Advance(RangeFilterViewModel.ApplyDelay);
        await TestWait.UntilAsync(() => Filter(text) is not null, () => "The text wasn't applied");
        Assert.Equal(new TextValue("Anna"), Filter(text));
        await ChipAsync("Source: contains \"Anna\"");

        // The space being typed isn't taken away.
        Assert.Equal("Anna ", editor.Text);

        editor.Text = "Ben";
        editor.Normalize();
        editor.NoValue!.IsChecked = true;
        Assert.Equal(new TextValue("Ben") { OrNone = true }, Filter(text));
        await ChipAsync("Source: contains \"Ben\", No value");

        editor.Text = string.Empty;
        editor.ApplyCommand.Execute(null);
        await ChipAsync("Source: No value");

        // What was typed and not applied goes with the filters.
        editor.Text = "Carl";
        bar.ClearAllCommand.Execute(null);
        Assert.Equal(string.Empty, editor.Text);
        clock.Advance(RangeFilterViewModel.ApplyDelay);
        Assert.Null(Filter(text));
    });

    [Fact]
    public Task Counts_ShowForChoicesRatingsAndNoValue() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        var custom = bar.Groups[^1];
        foreach (var group in bar.Groups)
        {
            group.IsExpanded = group == custom;
        }

        sender.Counts[FilterId(choice)] = new() { [Id(choice, 0)] = 12, [Id(choice, 1)] = 0, [None] = 7 };
        sender.Counts[FilterId(rating)] = new() { ["1"] = 9, ["2"] = 8, ["3"] = 7, ["4"] = 6, ["5"] = 5, [None] = 4 };
        sender.Counts[FilterId(number)] = new() { [None] = 3 };
        sender.Counts[FilterId(date)] = new() { [None] = 2 };
        sender.Counts[FilterId(text)] = new() { [None] = 1 };

        bar.Counts.SetOpen(true);
        await TestWait.UntilAsync(() => sender.Requests.Count == 1 && !bar.Counts.IsCounting, () => "No counts");

        var request = sender.Requests[0];
        Assert.Equal([FilterGroup.Custom], request.Groups);
        Assert.Equal([Id(choice, 0), Id(choice, 1), None], request.Values[FilterId(choice)]);
        Assert.Equal(["1", "2", "3", "4", "5", None], request.Values[FilterId(rating)]);
        Assert.Equal(["12", "0", "7"], Editor<MultiSelectFilterViewModel>(choice).Options.Select(option => option.Facet.Text));
        Assert.Equal([string.Empty, "9", "8", "7", "6", "5", "4"], Editor<SingleSelectFilterViewModel>(rating).Options.Select(option => option.Facet.Text));
        Assert.Equal("3 stars and up, 7 items", Editor<SingleSelectFilterViewModel>(rating).Options[3].AccessibleName);
        Assert.Equal("Distance: No value, 3 items", Editor<RangeFilterViewModel>(number).NoValue!.AccessibleName);
        Assert.Equal("2", Editor<DateRangeFilterViewModel>(date).NoValue!.Facet.Text);
        Assert.Equal("1", Editor<TextFilterViewModel>(text).NoValue!.Facet.Text);
    });

    [Fact]
    public Task ChangedFields_RebuildTheGroup_AndADeletedOnesFilterGoes() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        Editor<SingleSelectFilterViewModel>(rating).Selected = Editor<SingleSelectFilterViewModel>(rating).Options[3];
        Editor<MultiSelectFilterViewModel>(choice).Options[0].IsChecked = true;
        await TestWait.UntilAsync(() => bar.Chips.Count == 2, () => "No chips");

        var renamed = new CustomFieldDefinition(
            new CustomField { Id = choice.Field.Id, Name = "Occasion", Type = CustomFieldType.Choice, Position = 0, CreatedAt = DateTimeOffset.UnixEpoch },
            choice.Choices);
        SetFields(renamed, text);

        await ChipAsync("Occasion: Wedding");
        Assert.Equal(["Occasion", "Source"], bar.Groups[^1].Editors.Select(editor => editor.Title));
        Assert.Null(Filter(rating));

        SetFields();
        await TestWait.UntilAsync(() => bar.Chips.Count == 0 && bar.Groups.Count == 1, () => "The group is still there");
        Assert.True(source.Filters.IsEmpty);
    });

    [Fact]
    public Task Panel_ShowsTheControls_AndTheDropDownNamesItsRows() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        bar.Groups[^1].IsExpanded = true;
        var panel = new FilterPanelView { DataContext = bar };
        var window = new Window { Width = 400, Height = 1200, Content = panel };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var boxes = panel.GetVisualDescendants().OfType<CheckBox>().Where(box => box.IsEffectivelyVisible).Select(AutomationProperties.GetName).ToList();
        Assert.All(new[] { "Event: No value", "Distance: No value", "Taken over on: No value", "Source: No value" }, name => Assert.Contains(name, boxes));
        Assert.Contains(panel.GetVisualDescendants().OfType<TextBox>(), box => AutomationProperties.GetName(box) == "Source contains");
        var drop = panel.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Rating at least");

        drop.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("5 stars", AutomationProperties.GetName(drop.ContainerFromIndex(5)!));
        drop.IsDropDownOpen = false;
        window.Close();
    });

    [Fact]
    public Task RatingPickedFromTheOpenDropDown_Filters_AndTheFocusStaysInThePanel() => TestApp.RunAsync(async () =>
    {
        await CreateAsync();
        bar.Groups[^1].IsExpanded = true;
        var panel = new FilterPanelView { DataContext = bar };
        var button = new Button { Content = "Filters", Flyout = new Flyout { Content = panel } };
        var window = new Window { Width = 600, Height = 1200, Content = button };
        window.Show();
        button.Focus();
        button.Flyout.ShowAt(button);
        Dispatcher.UIThread.RunJobs();
        var drop = panel.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Rating at least");

        drop.Focus(NavigationMethod.Tab);
        Press(drop, Key.Down, KeyModifiers.Alt);
        Assert.True(drop.IsDropDownOpen);
        var row = drop.ContainerFromIndex(3)!;
        row.Focus(NavigationMethod.Directional);
        Press(row, Key.Enter);

        Assert.False(drop.IsDropDownOpen);
        await ChipAsync("Rating: 3 stars and up");
        Assert.Equal(new MultiSelectValue(["3"]), Filter(rating));
        Assert.True(drop.IsKeyboardFocusWithin);
        window.Close();
    });

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });
        Dispatcher.UIThread.RunJobs();
    }

    private static CustomFieldDefinition Field(string name, CustomFieldType type, string? unit = null, params string[] choices)
    {
        var field = new CustomField { Id = Id<CustomField>.New(), Name = name, Type = type, Unit = unit, Position = 0, CreatedAt = DateTimeOffset.UnixEpoch };
        return new CustomFieldDefinition(field, [.. choices.Select((text, index) => new CustomFieldChoice { Id = Id<CustomFieldChoice>.New(), FieldId = field.Id, Name = text, Position = index })]);
    }

    private static string FilterId(CustomFieldDefinition field) => CustomFieldFilterId.Of(field.Field.Id, field.Field.Type);

    private static string Id(CustomFieldDefinition field, int index) => field.Choices[index].Id.Value.ToString();

    private async Task CreateAsync(params CustomFieldDefinition[] fields)
    {
        source = new SearchResultSource(new LibraryItemsSource(sender, new FakeBrowserSession(open: false), clock), sender, registry);
        registry.ReplaceCustomFields(Filters(fields.Length == 0 ? [choice, rating, number, date, text] : fields));
        bar = new FilterBarViewModel(source, registry, localizer, clock: clock);
        await bar.OptionsLoaded;
        await source.CountAsync(CancellationToken.None);
        Dispatcher.UIThread.RunJobs();
    }

    private void SetFields(params CustomFieldDefinition[] fields)
    {
        registry.ReplaceCustomFields(Filters(fields));
        registry.RaiseCustomFieldsChanged();
    }

    private List<ICustomFieldFilter> Filters(IEnumerable<CustomFieldDefinition> fields) => [.. fields.Select((field, index) => factory.Create(field, index))];

    private FilterValue? Filter(CustomFieldDefinition field) => source.Filters.Get(FilterId(field));

    private T Editor<T>(CustomFieldDefinition field)
        where T : FilterEditorViewModel => Assert.IsType<T>(bar.Editors.Single(editor => editor.Id == FilterId(field)));

    private Task ChipAsync(string expected) => TestWait.UntilAsync(
        () => bar.Chips.Any(chip => chip.Text == expected),
        () => string.Join(" | ", bar.Chips.Select(chip => chip.Text)));

    private sealed class CountingSender : FakeSender
    {
        public List<CountFacetsQuery> Requests { get; } = [];

        public Dictionary<string, Dictionary<string, int>> Counts { get; } = [];

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case CountFacetsQuery query:
                    Requests.Add(query);
                    return new FacetCountResults(Counts.ToDictionary(pair => pair.Key, pair => new FacetCounts(pair.Key, new Dictionary<string, int>(pair.Value), false)));
                case SearchMediaQuery:
                    return new MediaSearchResults([], 0, [], SearchMode.Keyword, SemanticSearchStatus.Used);
                default:
                    return base.Handle(request);
            }
        }
    }
}
