using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;
using MediaFileClassifier.Infrastructure.Search;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomField;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomFieldChoice;
using MediaFileClassifier.UseCases.CustomFields.GetCustomFieldSearches;
using MediaFileClassifier.UseCases.CustomFields.UndoCustomFieldOperation;
using MediaFileClassifier.UseCases.CustomFields.UpdateCustomField;
using MediaFileClassifier.UseCases.SavedSearches.OpenSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.UpdateSavedSearch;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.CustomFields;

/// <summary>
/// The filters of custom fields (MFC-521) against a real library: what each type finds, its counts, and what happens to a
/// stored filter when its field or choice changes. Items are named by the order they're added in, from 1.
/// </summary>
public sealed class CustomFieldFilterTests : CustomFieldTestBase
{
    private readonly List<Id<MediaItem>> items = [];

    private FilterRegistry Registry => Bed.Services.GetRequiredService<FilterRegistry>();

    private FilterStateSerializer Serializer => Bed.Services.GetRequiredService<FilterStateSerializer>();

    [Theory]
    [InlineData("anna", false, "1")]
    [InlineData("ANNA", false, "1")]
    [InlineData("привет", false, "2")]
    [InlineData("100%", false, "3")]
    [InlineData("a_b", false, "")]
    [InlineData(" second line ", false, "1")]
    [InlineData("anna", true, "1,4")]
    [InlineData(null, true, "4")]
    public async Task Text_FindsWhatContainsIt_IgnoringCase(string? text, bool orNone, string expected)
    {
        var field = await CreateAsync("Source", CustomFieldType.Text);
        await AddAsync(field, CustomFieldValue.FromText("From Anna\nSecond line"), CustomFieldValue.FromText("ПРИВЕТ"), CustomFieldValue.FromText("100% a-b"), null);

        Assert.Equal(expected, await FindAsync(field, new TextValue(text) { OrNone = orNone }));
    }

    [Theory]
    [InlineData(5d, 20d, false, "2,3")]
    [InlineData(5.5d, null, false, "3")]
    [InlineData(null, 0d, false, "1")]
    [InlineData(null, 0d, true, "1,4")]
    [InlineData(null, null, true, "4")]
    [InlineData(30d, 40d, false, "")]
    public async Task Number_KeepsTheRange_BothEndsIncluded(double? min, double? max, bool orNone, string expected)
    {
        var field = await CreateAsync("Distance", CustomFieldType.Number);
        await AddAsync(field, CustomFieldValue.FromNumber(-1.5), CustomFieldValue.FromNumber(5), CustomFieldValue.FromNumber(20), null);

        Assert.Equal(expected, await FindAsync(field, new RangeValue(min, max) { OrNone = orNone }));
    }

    [Theory]
    [InlineData("today", "1")]
    [InlineData("last-7-days", "1,2")]
    [InlineData("last-year", "3")]
    [InlineData("someday", "")]
    public async Task Date_PresetsAreDaysAroundToday(string preset, string expected)
    {
        var field = await CreateAsync("Taken over", CustomFieldType.Date);
        var today = Today();
        await AddAsync(field, CustomFieldValue.FromDate(today), CustomFieldValue.FromDate(today.AddDays(-6)), CustomFieldValue.FromDate(new DateOnly(today.Year - 1, 12, 31)), null);

        // The clock of the tests is in the middle of a year, so six days ago isn't last year.
        Assert.Equal(expected, await FindAsync(field, new DateRangeValue(preset, null, null)));
    }

    [Fact]
    public async Task Date_OwnRangeEndsBeforeItsEnd_AndTakesItemsWithoutADay()
    {
        var field = await CreateAsync("Taken over", CustomFieldType.Date);
        await AddAsync(field, CustomFieldValue.FromDate(new DateOnly(2020, 5, 1)), CustomFieldValue.FromDate(new DateOnly(2020, 5, 2)), CustomFieldValue.FromDate(new DateOnly(2020, 5, 3)), null);
        var range = new DateRangeValue(null, At(2020, 5, 1), At(2020, 5, 3));

        Assert.Equal("1,2", await FindAsync(field, range));
        Assert.Equal("1,2,4", await FindAsync(field, range with { OrNone = true }));
        Assert.Equal("4", await FindAsync(field, new DateRangeValue(null, null, null) { OrNone = true }));
    }

    [Fact]
    public async Task Choice_FindsAnyPickedOneOrNone_WithCounts()
    {
        var field = await CreateAsync("Event", CustomFieldType.Choice, "Wedding", "Birthday", "Trip");
        var wedding = await ChoiceAsync(field, "Wedding");
        var birthday = await ChoiceAsync(field, "Birthday");
        var trip = await ChoiceAsync(field, "Trip");
        await AddAsync(field, wedding, birthday, wedding, null);

        Assert.Equal("1,3", await FindAsync(field, Pick(wedding)));
        Assert.Equal("1,2,3", await FindAsync(field, Pick(wedding, birthday)));
        Assert.Equal("1,3,4", await FindAsync(field, new MultiSelectValue([ICustomFieldFilter.NoValue, .. Pick(wedding).Values])));
        Assert.Equal(
            [(Text(wedding), 2), (Text(birthday), 1), (Text(trip), 0), (ICustomFieldFilter.NoValue, 1)],
            await CountAsync(field));
    }

    [Theory]
    [InlineData("1", "1,2,3")]
    [InlineData("3", "2,3")]
    [InlineData("5", "3")]
    [InlineData("none", "4")]
    [InlineData("6", "")]
    public async Task Rating_FindsTheStarsAndUp(string value, string expected)
    {
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        await AddAsync(field, CustomFieldValue.FromRating(1), CustomFieldValue.FromRating(3), CustomFieldValue.FromRating(5), null);

        Assert.Equal(expected, await FindAsync(field, new MultiSelectValue([value])));
        Assert.Equal([("1", 3), ("2", 2), ("3", 2), ("4", 1), ("5", 1), ("none", 1)], await CountAsync(field));
    }

    [Theory]
    [InlineData(CustomFieldType.Text)]
    [InlineData(CustomFieldType.Number)]
    [InlineData(CustomFieldType.Date)]
    public async Task OtherTypes_CountTheItemsWithoutAValue(CustomFieldType type)
    {
        var field = await CreateAsync("Remark", type);
        await AddAsync(field, type switch
        {
            CustomFieldType.Text => CustomFieldValue.FromText("a"),
            CustomFieldType.Number => CustomFieldValue.FromNumber(1),
            _ => CustomFieldValue.FromDate(new DateOnly(2020, 1, 1)),
        }, null, null);

        Assert.Equal([(ICustomFieldFilter.NoValue, 2)], await CountAsync(field));
    }

    [Fact]
    public async Task TwoFields_CombineAsAnd()
    {
        var stars = await CreateAsync("Stars", CustomFieldType.Rating);
        var distance = await CreateAsync("Distance", CustomFieldType.Number);
        await AddAsync(stars, CustomFieldValue.FromRating(4), CustomFieldValue.FromRating(4), CustomFieldValue.FromRating(1));
        await SetAsync(items[1], distance, CustomFieldValue.FromNumber(7));

        var state = await StateAsync(stars, new MultiSelectValue(["3"]));
        state = state.Set(CustomFieldFilterId.Of(distance, CustomFieldType.Number), new RangeValue(1, null));

        Assert.Equal("2", await FindAsync(state));
    }

    [Theory]
    [InlineData(CustomFieldType.Text)]
    [InlineData(CustomFieldType.Number)]
    [InlineData(CustomFieldType.Date)]
    [InlineData(CustomFieldType.Choice)]
    [InlineData(CustomFieldType.Rating)]
    public async Task EachType_FindsTheSame_AloneAndWithAnotherField(CustomFieldType type)
    {
        var field = await CreateAsync("Field", type, type == CustomFieldType.Choice ? ["Wedding", "Birthday"] : []);
        var every = await CreateAsync("Every", CustomFieldType.Number);
        var (match, other, filter, orNone) = type switch
        {
            CustomFieldType.Text => (CustomFieldValue.FromText("anna"), CustomFieldValue.FromText("bob"), (FilterValue)new TextValue("ann"), (FilterValue)new TextValue("ann") { OrNone = true }),
            CustomFieldType.Number => (CustomFieldValue.FromNumber(5), CustomFieldValue.FromNumber(50), new RangeValue(1, 10), new RangeValue(1, 10) { OrNone = true }),
            CustomFieldType.Date => (CustomFieldValue.FromDate(new DateOnly(2020, 5, 1)), CustomFieldValue.FromDate(new DateOnly(2021, 5, 1)), new DateRangeValue(null, At(2020, 1, 1), At(2021, 1, 1)), new DateRangeValue(null, At(2020, 1, 1), At(2021, 1, 1)) { OrNone = true }),
            CustomFieldType.Rating => (CustomFieldValue.FromRating(4), CustomFieldValue.FromRating(2), new MultiSelectValue(["3"]), new MultiSelectValue([ICustomFieldFilter.NoValue])),
            _ => (await ChoiceAsync(field, "Wedding"), await ChoiceAsync(field, "Birthday"), Pick(await ChoiceAsync(field, "Wedding")), new MultiSelectValue([Text(await ChoiceAsync(field, "Wedding")), ICustomFieldFilter.NoValue])),
        };
        await AddAsync(field, match, other, null);
        foreach (var item in items)
        {
            await SetAsync(item, every, CustomFieldValue.FromNumber(1));
        }

        foreach (var (value, expected) in new[] { (filter, "1"), (orNone, type == CustomFieldType.Rating ? "3" : "1,3") })
        {
            var alone = await StateAsync(field, value);
            Assert.Equal(expected, await FindAsync(alone));
            Assert.Equal(expected, await FindAsync(alone.Set(CustomFieldFilterId.Of(every, CustomFieldType.Number), new RangeValue(1, 1))));
        }
    }

    [Theory]
    [InlineData(true, "3,2,1")]
    [InlineData(false, "1,2,3")]
    public async Task FiltersOfTwoFields_AndTheSortByAThird_WorkTogether(bool ascending, string expected)
    {
        var stars = await CreateAsync("Stars", CustomFieldType.Rating);
        var source = await CreateAsync("Source", CustomFieldType.Text);
        var distance = await CreateAsync("Distance", CustomFieldType.Number);
        await AddAsync(stars, CustomFieldValue.FromRating(5), CustomFieldValue.FromRating(4), CustomFieldValue.FromRating(3), CustomFieldValue.FromRating(1), CustomFieldValue.FromRating(5));
        for (var i = 0; i < items.Count; i++)
        {
            await SetAsync(items[i], distance, CustomFieldValue.FromNumber(30 - i));
            await SetAsync(items[i], source, CustomFieldValue.FromText(i == 4 ? "station" : "harbour"));
        }

        var state = (await StateAsync(stars, new MultiSelectValue(["3"])))
            .Set(CustomFieldFilterId.Of(source, CustomFieldType.Text), new TextValue("harbour"));
        var filter = state.ApplyTo(SearchFilter.None, Registry);

        var listed = await Bed.Open.Search.ListAsync(filter, SortMode.CustomField, ascending, 0, 10, null, distance, Token);
        Assert.Equal(expected, Numbers(listed.Documents.Select(document => document.ItemId)));

        var found = await Bed.Open.Search.FindKeywordMatchesAsync(
            new KeywordSearch(["harbour"], filter, KeywordFieldWeights.Default, SortMode.CustomField, ascending, 0, 10) { SortFieldId = distance },
            Token);
        Assert.Equal(expected, Numbers(found.Matches.Select(match => match.ItemId)));
    }

    [Fact]
    public async Task StoredFilter_ComesBackAsItWas()
    {
        var text = await CreateAsync("Source", CustomFieldType.Text);
        var number = await CreateAsync("Distance", CustomFieldType.Number);
        var date = await CreateAsync("Taken over", CustomFieldType.Date);
        var state = (await StateAsync(text, new TextValue(" Anna ") { OrNone = true }))
            .Set(CustomFieldFilterId.Of(number, CustomFieldType.Number), new RangeValue(null, null) { OrNone = true })
            .Set(CustomFieldFilterId.Of(date, CustomFieldType.Date), new DateRangeValue("last-year", null, null) { OrNone = true });

        Assert.Equal(state, Serializer.Deserialize(FilterStateSerializer.Serialize(state), out var isFieldGone));
        Assert.False(isFieldGone);
    }

    [Fact]
    public async Task StoredFilter_OfADeletedField_IsIgnoredUntilTheUndo()
    {
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        await AddAsync(field, CustomFieldValue.FromRating(5), null);
        var json = await StoreAsync(field, new MultiSelectValue(["5"]));

        var deleted = await SendAsync(new DeleteCustomFieldCommand(field));

        Assert.True(Serializer.Deserialize(json, out var isFieldGone).IsEmpty);
        Assert.True(isFieldGone);

        await SendAsync(new UndoCustomFieldOperationCommand(deleted.OperationId!.Value));

        Assert.Equal("1", await FindAsync(Serializer.Deserialize(json, out isFieldGone)));
        Assert.False(isFieldGone);
    }

    [Fact]
    public async Task StoredFilter_OfAChangedType_IsIgnoredUntilTheUndo()
    {
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        await AddAsync(field, CustomFieldValue.FromRating(5), null);
        var json = await StoreAsync(field, new MultiSelectValue(["5"]));

        var changed = await SendAsync(new UpdateCustomFieldCommand(new CustomFieldUpdate(field, "Stars", CustomFieldType.Number, null, [])));

        Assert.Null(changed.Error);
        Assert.True(Serializer.Deserialize(json, out var isFieldGone).IsEmpty);
        Assert.True(isFieldGone);

        await SendAsync(new UndoCustomFieldOperationCommand(changed.OperationId!.Value));

        Assert.Equal("1", await FindAsync(Serializer.Deserialize(json)));
    }

    [Fact]
    public async Task StoredFilter_WithADeletedChoice_KeepsTheOthers()
    {
        var field = await CreateAsync("Event", CustomFieldType.Choice, "Wedding", "Birthday");
        var wedding = await ChoiceAsync(field, "Wedding");
        var birthday = await ChoiceAsync(field, "Birthday");
        await AddAsync(field, wedding, birthday, null);
        var both = await StoreAsync(field, Pick(wedding, birthday));
        var one = await StoreAsync(field, Pick(wedding));

        await SendAsync(new DeleteCustomFieldChoiceCommand(wedding.ChoiceId!.Value));

        Assert.Equal("2", await FindAsync(Serializer.Deserialize(both, out var isFieldGone)));
        Assert.True(isFieldGone);
        Assert.True(Serializer.Deserialize(one, out isFieldGone).IsEmpty);
        Assert.True(isFieldGone);
    }

    [Fact]
    public async Task RenamedField_KeepsItsFilterAndShowsTheNewName()
    {
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        await AddAsync(field, CustomFieldValue.FromRating(5), null);
        var json = await StoreAsync(field, new MultiSelectValue(["5"]));

        await SendAsync(new UpdateCustomFieldCommand(new CustomFieldUpdate(field, "Quality", CustomFieldType.Rating, null, [])));

        Assert.Equal("1", await FindAsync(Serializer.Deserialize(json)));
        Assert.Equal("Quality", Assert.Single(Registry.CustomFields).DisplayName);
    }

    [Fact]
    public async Task SavedSearchesOfAField_AreNamed()
    {
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        var other = await CreateAsync("Distance", CustomFieldType.Number);
        await SaveAsync("Zoo", await StoreAsync(field, new MultiSelectValue(["5"])));
        await SaveAsync("Best", await StoreAsync(field, new MultiSelectValue(["4"])));
        await SaveAsync("Far", await StoreAsync(other, new RangeValue(10, null)));
        await SaveAsync("Plain", null);

        Assert.Equal(["Best", "Zoo"], await SendAsync(new GetCustomFieldSearchesQuery(field)));
    }

    [Fact]
    public async Task LibraryOpened_FiltersOfCustomFieldsComeBack_OnceTheFieldsAreRead()
    {
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        var state = await StateAsync(field, new MultiSelectValue(["5"]));
        var session = new TestSession(null);
        var app = CreateApp(session, FilterStateSerializer.Serialize(state));

        await session.SetCurrentAsync(Bed.Open);
        app.Store.IsLibraryOpen = true;
        await app.Persistence.Restored;

        Assert.Equal(state, app.Source.Filters);
        Assert.Equal(state, app.Serializer.Deserialize(app.Store.Get(FilterSettings.LastFilters)));

        // Another library, without the field and with nothing stored.
        await using var other = await LibraryTestBed.CreateAsync();
        app.Store.SetValue(FilterSettings.LastFilters, string.Empty);
        app.Store.IsLibraryOpen = false;
        await session.SetCurrentAsync(other.Library);
        app.Store.IsLibraryOpen = true;
        await app.Fields.EnsureLoadedAsync();

        Assert.True(app.Source.Filters.IsEmpty);
        Assert.Empty(app.Registry.CustomFields);
    }

    [Fact]
    public async Task FiltersClearedWhileTheFieldsAreRead_StayCleared()
    {
        var date = new DateFilter(Bed.Library.Clock);
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        var state = (await StateAsync(field, new MultiSelectValue(["5"]))).Set(date.Id, new DateRangeValue("today", null, null));
        var session = new TestSession(null);
        var app = CreateApp(session, FilterStateSerializer.Serialize(state), date);
        using var gate = new ManualResetEventSlim();
        app.Registry.CustomFieldsChanged += (_, _) => gate.Wait(TimeSpan.FromSeconds(30));

        await session.SetCurrentAsync(Bed.Open);
        app.Store.IsLibraryOpen = true;
        Assert.NotNull(app.Source.Filters.Get(date.Id));
        app.Source.SetFilters(FilterState.Empty);
        gate.Set();
        await app.Persistence.Restored;

        Assert.True(app.Source.Filters.IsEmpty);
    }

    [Fact]
    public async Task FieldsThatCannotBeRead_LeaveTheStoredFiltersAlone()
    {
        var date = new DateFilter(Bed.Library.Clock);
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        var stored = await StoreAsync(field, new MultiSelectValue(["5"]));
        var broken = await LibraryTestBed.CreateAsync();
        await broken.DisposeAsync();
        var session = new TestSession(null);
        var app = CreateApp(session, stored, date);

        await session.SetCurrentAsync(broken.Library);
        app.Store.IsLibraryOpen = true;
        await app.Persistence.Restored;
        app.Source.SetFilters(FilterState.Empty.Set(date.Id, new DateRangeValue("today", null, null)));

        Assert.False(app.Fields.IsLoaded);
        Assert.Equal(stored, app.Store.Get(FilterSettings.LastFilters));
    }

    [Fact]
    public async Task UpdateOfASavedSearchWithAGoneFilter_UndonePutsTheStoredFilterBack()
    {
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        var stored = await StoreAsync(field, new MultiSelectValue(["5"]));
        await SaveAsync("Best", stored);
        var id = Assert.Single(await Bed.Open.SavedSearches.GetAllAsync(Token)).Id;
        await SendAsync(new DeleteCustomFieldCommand(field));
        var opened = await SendAsync(new OpenSavedSearchQuery(id));
        Assert.True(opened!.IsFieldGone);

        await SendAsync(new UpdateSavedSearchCommand(id, opened.Search! with { Text = "cat" }));
        await SendAsync(new UpdateSavedSearchCommand(id, opened.Search!) { Stored = opened.Stored });

        var query = Assert.Single(await Bed.Open.SavedSearches.GetAllAsync(Token)).Query;
        Assert.Equal(("dog", stored), (query.Text, query.FiltersJson));
    }

    [Fact]
    public async Task SupersededRead_CompletesOnlyOnceTheFieldsAreRegistered()
    {
        await CreateAsync("Stars", CustomFieldType.Rating);
        for (var i = 0; i < 20; i++)
        {
            var app = CreateApp(new TestSession(Bed.Open), string.Empty);
            var first = app.Fields.ReloadAsync();
            _ = app.Fields.ReloadAsync();
            await first;
            Assert.Single(app.Registry.CustomFields);
        }
    }

    [Fact]
    public async Task FilterOfADeletedField_FromAListReadBefore_IsNotApplied()
    {
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        var state = await StateAsync(field, new MultiSelectValue(["5"]));
        var app = CreateApp(new TestSession(Bed.Open), string.Empty);
        await SendAsync(new DeleteCustomFieldCommand(field));
        await app.Fields.ReloadAsync();

        app.Source.SetFilters(state);

        Assert.True(app.Source.Filters.IsEmpty);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not JSON")]
    [InlineData("[]")]
    [InlineData("""{"filters":[{"id":5},7,{"id":"tags"}]}""")]
    public void FieldsOfStoredFilters_UnreadableOrWithoutAny_AreNone(string? json) => Assert.Empty(CustomFieldFilterId.FieldsOf(json));

    [Fact]
    public async Task FieldsReplacedByAnotherLibrarys_BeforeItsFiltersAreRestored_SaveNothing()
    {
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        var state = await StateAsync(field, new MultiSelectValue(["5"]));
        var session = new TestSession(null);
        var app = CreateApp(session, FilterStateSerializer.Serialize(state));
        await session.SetCurrentAsync(Bed.Open);
        app.Store.IsLibraryOpen = true;
        await app.Persistence.Restored;
        await using var other = await LibraryTestBed.CreateAsync();
        var writes = app.Store.WriteCount;

        await session.SetCurrentAsync(other.Library);
        await app.Fields.EnsureLoadedAsync();

        Assert.True(app.Source.Filters.IsEmpty);
        Assert.Equal(writes, app.Store.WriteCount);
    }

    [Fact]
    public async Task FilterInForce_GoesWithItsField_AndStaysAwayAfterTheUndo()
    {
        var stars = await CreateAsync("Stars", CustomFieldType.Rating);
        var distance = await CreateAsync("Distance", CustomFieldType.Number);
        var kept = await StateAsync(distance, new RangeValue(1, null));
        var source = Bed.Services.GetRequiredService<SearchResultSource>();
        source.SetFilters(kept.Set((await FilterAsync(stars)).Id, new MultiSelectValue(["5"])));

        var deleted = await SendAsync(new DeleteCustomFieldCommand(stars));

        Assert.Equal(kept, source.Filters);

        await SendAsync(new UndoCustomFieldOperationCommand(deleted.OperationId!.Value));

        Assert.Equal(kept, source.Filters);
        Assert.Equal(2, Registry.CustomFields.Count);
    }

    private App CreateApp(TestSession session, string stored, params IFilterDefinition[] builtIn)
    {
        var registry = new FilterRegistry(builtIn);
        var serializer = new FilterStateSerializer(registry, NullLogger<FilterStateSerializer>.Instance);
        var fields = new CustomFieldFilters(session, registry, new CustomFieldFilterFactory(Bed.Library.Clock), NullLogger<CustomFieldFilters>.Instance);
        var store = new InMemorySettingsStore { IsLibraryOpen = true };
        store.SetValue(FilterSettings.RestoreOnStart, true);
        store.SetValue(FilterSettings.LastFilters, stored);
        store.IsLibraryOpen = false;
        var sender = new FakeSender();
        var source = new SearchResultSource(new LibraryItemsSource(sender, session, Bed.Library.Clock), sender, registry);
        return new App(registry, serializer, fields, store, source, new FilterStatePersistence(source, store, serializer, NullLogger<FilterStatePersistence>.Instance, fields));
    }

    private static DateTimeOffset At(int year, int month, int day) => new(year, month, day, 0, 0, 0, TimeSpan.Zero);

    private static string Text(CustomFieldValue choice) => choice.ChoiceId!.Value.Value.ToString();

    private static MultiSelectValue Pick(params CustomFieldValue[] choices) => new([.. choices.Select(Text)]);

    private DateOnly Today() => DateOnly.FromDateTime(((TimeProvider)Bed.Library.Clock).GetLocalNow().DateTime);

    private async Task AddAsync(Id<CustomField> field, params CustomFieldValue?[] values)
    {
        foreach (var value in values)
        {
            var item = items.Count == 0 ? Bed.Item : await Bed.AddItemAsync(items.Count + 1);
            items.Add(item.Id);
            if (value is not null)
            {
                await SetAsync(item, field, value);
            }
        }
    }

    private Task SetAsync(Id<MediaItem> item, Id<CustomField> field, CustomFieldValue value) =>
        SendAsync(new UseCases.Metadata.EditMetadata.EditMetadataCommand([item], [new UseCases.Metadata.EditMetadata.MetadataEdit.SetCustomField(field, value)]));

    private async Task<ICustomFieldFilter> FilterAsync(Id<CustomField> field)
    {
        await Bed.Services.GetRequiredService<CustomFieldFilters>().EnsureLoadedAsync();
        return Registry.CustomFields.Single(filter => filter.Field.Field.Id == field);
    }

    private async Task<FilterState> StateAsync(Id<CustomField> field, FilterValue value) => FilterState.Empty.Set((await FilterAsync(field)).Id, value);

    private async Task<string> StoreAsync(Id<CustomField> field, FilterValue value) => FilterStateSerializer.Serialize(await StateAsync(field, value));

    private async Task<string> FindAsync(Id<CustomField> field, FilterValue value) => await FindAsync(await StateAsync(field, value));

    private string Numbers(IEnumerable<Id<MediaItem>> found) =>
        string.Join(',', found.Select(item => (items.IndexOf(item) + 1).ToString(CultureInfo.InvariantCulture)));

    private async Task<string> FindAsync(FilterState state)
    {
        var filter = state.ApplyTo(SearchFilter.None, Registry);
        Assert.NotEmpty(filter.Conditions ?? []);
        using var index = new SearchIndex(Bed.Session, NullLogger<SearchIndex>.Instance);
        var results = await index.SearchAsync(new SearchQuery { Filter = filter }, Token);
        return string.Join(',', results.Hits.Select(match => items.IndexOf(match.ItemId) + 1).Order().Select(number => number.ToString(CultureInfo.InvariantCulture)));
    }

    private async Task<(string Value, int Count)[]> CountAsync(Id<CustomField> field)
    {
        var filter = Assert.IsAssignableFrom<IFacetFilter>(await FilterAsync(field));
        var values = await filter.GetFacetValuesAsync(Token);
        var counts = await Bed.Open.Search.CountFacetsAsync(new FacetScope(SearchFilter.None), [new FacetRequest(filter, values)], Token);
        return [.. values.Zip(Assert.Single(counts))];
    }

    private Task SaveAsync(string name, string? filters) => Bed.Open.SavedSearches.AddAsync(
        new SavedSearch(Id<SavedSearch>.New(), name, SavedSearchQuery.ForText("dog", filters, SortMode.Relevance, false), Bed.Library.Clock.Tick()), Token);

    private sealed record App(FilterRegistry Registry, FilterStateSerializer Serializer, CustomFieldFilters Fields, InMemorySettingsStore Store, SearchResultSource Source, FilterStatePersistence Persistence);
}
