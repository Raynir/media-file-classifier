using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.Search.Filters;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// Custom fields in a library package and its merge (MFC-1227).
/// </summary>
public sealed class LibraryPackageCustomFieldTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = LibraryTestBed.Start;
    private readonly TemporaryFolder output = new();
    private LibraryTestBed source = null!;
    private LibraryTestBed target = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string PackagePath => output.Combine("fields" + LibraryPackageFormat.Extension);

    public async ValueTask InitializeAsync()
    {
        source = await LibraryTestBed.CreateAsync();
        target = await LibraryTestBed.CreateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        await target.DisposeAsync();
        output.Dispose();
    }

    [Fact]
    public async Task ExportAndImport_IntoAnEmptyLibrary_BringBackEveryTypeAndValue()
    {
        var (from, to) = await PairAsync();
        var (empty, emptyTo) = await PairAsync(2);
        var values = new Dictionary<string, CustomFieldValue>
        {
            ["Note"] = CustomFieldValue.FromText("Grandma's garden; \"old\"\nsecond line"),
            ["Distance"] = CustomFieldValue.FromNumber(-1234.56789),
            ["Taken on"] = CustomFieldValue.FromDate(new DateOnly(1999, 12, 31)),
            ["Stars"] = CustomFieldValue.FromRating(4),
        };
        foreach (var (name, value) in values)
        {
            await SetAsync(source, from, await AddAsync(source, name, value.Type, name == "Distance" ? "km" : null), value);
        }

        var choice = await AddAsync(source, "Event", CustomFieldType.Choice, null, "Wedding", "Birthday");
        await SetAsync(source, from, choice, await ChoiceAsync(source, choice, "Birthday"));
        await AddAsync(source, "Unused", CustomFieldType.Text);

        var result = await MergeAsync((from, to), (empty, emptyTo));

        var fields = await target.Library.CustomFields.GetAllAsync(cancellationToken: Token);
        Assert.Equal(["Note", "Distance", "Taken on", "Stars", "Event", "Unused"], fields.Select(field => field.Field.Name));
        Assert.Equal("km", fields[1].Field.Unit);
        Assert.Equal(["Wedding", "Birthday"], fields[4].Choices.Select(own => own.Name));
        foreach (var (name, value) in values)
        {
            Assert.Equal(value, await GetAsync(to, name));
        }

        Assert.Equal("Birthday", (await GetAsync(to, "Event"))!.ChoiceName);
        Assert.Empty((await target.Library.Metadata.GetAsync(emptyTo.Id, Token)).CustomValues);
        var data = result.LibraryData;
        Assert.Equal((6, 0, 0, 0), (data.CustomFieldsAdded, data.CustomFieldsMatched, data.CustomFieldsRenamed, data.CustomFieldChoicesAdded));
        Assert.Equal(PackageItemChangeKinds.CustomFields, Assert.Single(result.Changes).Kinds);
        Assert.Contains(to.Id, await SearchAsync("garden"));
        Assert.Contains(to.Id, await SearchAsync("birthday"));

        var again = await MergeAsync((from, to), (empty, emptyTo));

        Assert.Empty(again.Changes);
        Assert.Empty(again.Conflicts);
        Assert.Equal((0, 6), (again.LibraryData.CustomFieldsAdded, again.LibraryData.CustomFieldsMatched));
    }

    [Fact]
    public async Task Selection_CarriesOnlyTheFieldsItsItemsUse()
    {
        var (from, _) = await PairAsync();
        var (other, _) = await PairAsync(2);
        var used = await AddAsync(source, "Used", CustomFieldType.Choice, null, "A", "B");
        await SetAsync(source, from, used, await ChoiceAsync(source, used, "A"));
        await SetAsync(source, other, await AddAsync(source, "Elsewhere", CustomFieldType.Text), CustomFieldValue.FromText("x"));

        await source.Library.PackageWriter.WriteAsync(
            LibraryPackageOptions.Default with { Scope = PackageScope.Selection, ItemIds = [from.Id] }, PackagePath, cancellationToken: Token);

        Assert.Equal("Used", Assert.Single(PackageFile.Rows(PackagePath, "SELECT name FROM custom_fields"))[0]);
        Assert.Equal(2, PackageFile.Count(PackagePath, "custom_field_choices"));
        Assert.Equal(1, PackageFile.Count(PackagePath, "custom_field_values"));
    }

    [Fact]
    public async Task Merge_KeepsTheItemsOwnValues_WhenThePackageChangesSomethingElse()
    {
        var (from, to) = await PairAsync();
        var own = await AddAsync(target, "Mine", CustomFieldType.Text);
        await SetAsync(target, to, own, CustomFieldValue.FromText("lighthouse"));
        await source.Library.Metadata.UpdateAsync(from.Id, metadata => metadata.AddTag(TagName.From("beach"), T0), Token);

        await MergeAsync((from, to));

        Assert.Equal("lighthouse", (await GetAsync(to, "Mine"))!.Text);
        Assert.Contains(to.Id, await SearchAsync("lighthouse"));
    }

    [Fact]
    public async Task Format10Package_WithoutTheTables_OpensAndMerges()
    {
        var (from, to) = await PairAsync();
        await source.Library.Metadata.UpdateAsync(from.Id, metadata => metadata.AddTag(TagName.From("beach"), T0), Token);
        await source.Library.SavedSearches.AddAsync(SavedSearch.Create("Dogs", SavedSearchQuery.ForText("dog", null, SortMode.Name, false), T0), Token);
        await WriteAsync();
        PackageFile.Execute(PackagePath, "DROP TABLE custom_field_values; DROP TABLE custom_field_choices; DROP TABLE custom_fields; ALTER TABLE saved_searches DROP COLUMN sort_field_id; UPDATE manifest SET value = '1.0' WHERE key = 'format_version'");

        var validation = await new LibraryPackageValidator().ValidateAsync(PackagePath, Token);
        var result = await MergeWrittenAsync((from, to));

        Assert.True(validation.IsValid, string.Join("; ", validation.Problems));
        Assert.Equal(1, Assert.Single(result.Changes).TagsAdded);
        Assert.Equal(0, result.LibraryData.CustomFieldsAdded);
        Assert.Equal(SortMode.Name, Assert.Single(await target.Library.SavedSearches.GetAllAsync(Token)).Query.Sort);
    }

    [Fact]
    public async Task SavedSearch_SortedByAField_UsesTheLibrarysOwnField_OrTheDefaultOrderWithoutIt()
    {
        var incoming = await AddAsync(source, "Distance", CustomFieldType.Number);
        var own = await AddAsync(target, "Distance", CustomFieldType.Number);
        var byField = SavedSearchQuery.ForText("dog", null, SortMode.CustomField, false).WithSortField(incoming);
        await source.Library.SavedSearches.AddAsync(SavedSearch.Create("By distance", byField, T0), Token);
        await source.Library.SavedSearches.AddAsync(SavedSearch.Create("By a deleted field", byField.WithSortField(Id<CustomField>.New()), T0), Token);

        var filtersOnly = SavedSearchQuery.ForText(null, "{}", SortMode.CustomField, false).WithSortField(Id<CustomField>.New());
        await source.Library.SavedSearches.AddAsync(SavedSearch.Create("Filters by a deleted field", filtersOnly, T0), Token);

        await MergeAsync();

        var stored = (await target.Library.SavedSearches.GetAllAsync(Token)).ToDictionary(search => search.Name, search => search.Query);
        Assert.Equal(byField.WithSortField(own), stored["By distance"]);
        Assert.Equal(SavedSearchQuery.ForText("dog", null, SortMode.Relevance, true), stored["By a deleted field"]);

        // Filters alone have no relevance to sort by.
        Assert.Equal((SortMode.Date, true), (stored["Filters by a deleted field"].Sort, stored["Filters by a deleted field"].SortDescending));
    }

    [Fact]
    public async Task SavedSearch_SortedByADeletedField_IsTheSame_InItsOwnLibrary()
    {
        var query = SavedSearchQuery.ForText("dog", null, SortMode.CustomField, false).WithSortField(Id<CustomField>.New());
        var search = SavedSearch.Create("By a deleted field", query, T0);
        await source.Library.SavedSearches.AddAsync(search, Token);
        await target.Library.SavedSearches.AddAsync(new SavedSearch(search.Id, search.Name, query, T0, T0), Token);

        var result = await MergeAsync();

        Assert.Equal((0, 0), (result.LibraryData.SavedSearchesAdded, result.LibraryData.SavedSearchesKept));
        Assert.Equal(query, Assert.Single(await target.Library.SavedSearches.GetAllAsync(Token)).Query);
    }

    [Fact]
    public async Task Selection_CarriesTheFieldASavedSearchIsSortedBy()
    {
        var (from, _) = await PairAsync();
        var field = await AddAsync(source, "Distance", CustomFieldType.Number);
        await AddAsync(source, "Unused", CustomFieldType.Number);
        await source.Library.SavedSearches.AddAsync(
            SavedSearch.Create("By distance", SavedSearchQuery.ForText("dog", null, SortMode.CustomField, false).WithSortField(field), T0), Token);

        await source.Library.PackageWriter.WriteAsync(
            LibraryPackageOptions.Default with { Scope = PackageScope.Selection, ItemIds = [from.Id] }, PackagePath, cancellationToken: Token);

        Assert.Equal("Distance", Assert.Single(PackageFile.Rows(PackagePath, "SELECT name FROM custom_fields"))[0]);
    }

    [Fact]
    public async Task Selection_CarriesTheFieldASavedSearchFiltersBy()
    {
        var (from, _) = await PairAsync();
        var field = await AddAsync(source, "Stars", CustomFieldType.Rating);
        await AddAsync(source, "Unused", CustomFieldType.Number);
        var filters = FilterStateSerializer.Serialize(FilterState.Empty.Set(CustomFieldFilterId.Of(field, CustomFieldType.Rating), new MultiSelectValue(["3"])));
        await source.Library.SavedSearches.AddAsync(SavedSearch.Create("Best", SavedSearchQuery.ForText("dog", filters, SortMode.Name, false), T0), Token);

        await source.Library.PackageWriter.WriteAsync(
            LibraryPackageOptions.Default with { Scope = PackageScope.Selection, ItemIds = [from.Id] }, PackagePath, cancellationToken: Token);

        Assert.Equal("Stars", Assert.Single(PackageFile.Rows(PackagePath, "SELECT name FROM custom_fields"))[0]);
    }

    [Fact]
    public async Task Format11Package_WithoutATable_IsRefused()
    {
        await WriteAsync();
        PackageFile.Execute(PackagePath, "DROP TABLE custom_field_values");

        var validation = await new LibraryPackageValidator().ValidateAsync(PackagePath, Token);

        Assert.Equal(LibraryPackageProblemKind.MissingTable, Assert.Single(validation.Problems).Kind);
    }

    [Fact]
    public async Task SameNameAndType_Joins_AddsMissingChoices_AndKeepsTheLibrarysValueAsAConflict()
    {
        var (from, to) = await PairAsync();
        var (from2, to2) = await PairAsync(2);
        var theirs = await AddAsync(source, "EVENT", CustomFieldType.Choice, null, "Trip", "wedding");
        await SetAsync(source, from, theirs, await ChoiceAsync(source, theirs, "Trip"));
        await SetAsync(source, from2, theirs, await ChoiceAsync(source, theirs, "wedding"));
        var own = await AddAsync(target, "Event", CustomFieldType.Choice, null, "Wedding", "Birthday");
        await SetAsync(target, to, own, await ChoiceAsync(target, own, "Birthday"));
        await SetAsync(target, to2, own, await ChoiceAsync(target, own, "Wedding"));

        var result = await MergeAsync((from, to), (from2, to2));

        var field = Assert.Single(await target.Library.CustomFields.GetAllAsync(cancellationToken: Token));
        Assert.Equal((own, "Event"), (field.Field.Id, field.Field.Name));
        Assert.Equal(["Wedding", "Birthday", "Trip"], field.Choices.Select(choice => choice.Name));
        Assert.Equal((0, 1, 1), (result.LibraryData.CustomFieldsAdded, result.LibraryData.CustomFieldsMatched, result.LibraryData.CustomFieldChoicesAdded));
        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal((to.Id, PackageConflictKind.CustomField, own), (conflict.TargetItemId, conflict.Kind, conflict.CustomFieldId));
        Assert.Equal("Birthday", (await GetAsync(to, "Event"))!.ChoiceName);

        await target.Library.PackageMerger.TakeIncomingAsync([conflict], new MetadataOperation(MetadataOperationKind.Import), Token);

        Assert.Equal("Trip", (await GetAsync(to, "Event"))!.ChoiceName);
        Assert.Contains(to.Id, await SearchAsync("trip"));
    }

    [Fact]
    public async Task SameNameWithAnotherType_GetsImported_AndJoinsItNextTime()
    {
        var (from, to) = await PairAsync();
        await SetAsync(source, from, await AddAsync(source, "Event", CustomFieldType.Rating), CustomFieldValue.FromRating(3));
        await AddAsync(target, "Event", CustomFieldType.Text);

        var first = await MergeAsync((from, to));
        var second = await MergeAsync((from, to));

        Assert.Equal(["Event", "Event (imported)"], await NamesAsync());
        Assert.Equal(3, (await GetAsync(to, "Event (imported)"))!.Rating);
        Assert.Equal((1, 1), (first.LibraryData.CustomFieldsAdded, first.LibraryData.CustomFieldsRenamed));
        Assert.Equal((0, 1), (second.LibraryData.CustomFieldsAdded, second.LibraryData.CustomFieldsMatched));
    }

    [Theory]
    [InlineData("Event (imported)", CustomFieldType.Rating, 2)]
    [InlineData("event (imported 3)", CustomFieldType.Rating, 2)]
    [InlineData("Event (imported)", CustomFieldType.Number, 3)]
    [InlineData("Ev (imported)", CustomFieldType.Rating, 3)]
    public async Task ImportedFieldOfAnotherLibrary_JoinsOnlyTheExactNameAndType(string existing, CustomFieldType type, int count)
    {
        await AddAsync(source, "Event", CustomFieldType.Rating);
        await AddAsync(target, "Event", CustomFieldType.Text);
        await AddAsync(target, existing, type);

        await MergeAsync();

        Assert.Equal(count, (await NamesAsync()).Length);
    }

    [Fact]
    public async Task FieldRenamedSince_IsFoundByItsId_EvenWhenAnotherFieldHasTheNameNow()
    {
        var (from, to) = await PairAsync();
        var id = await AddAsync(source, "Place", CustomFieldType.Text);
        await SetAsync(source, from, id, CustomFieldValue.FromText("Rome"));
        await AddAsync(target, "Place", CustomFieldType.Text);
        await target.Library.CustomFields.AddAsync(new CustomField { Id = id, Name = "City", Type = CustomFieldType.Text, CreatedAt = T0 }, [], Token);

        await MergeAsync((from, to));

        Assert.Equal(["Place", "City"], await NamesAsync());
        Assert.Equal("Rome", (await GetAsync(to, "City"))!.Text);
        Assert.Null(await GetAsync(to, "Place"));
    }

    [Theory]
    [InlineData("km", "mi", 2)]
    [InlineData("km", "KM", 1)]
    [InlineData(null, "mi", 1)]
    [InlineData("km", null, 1)]
    public async Task NumberFields_WithDifferentUnits_StayApart(string? own, string? incoming, int count)
    {
        await AddAsync(source, "Distance", CustomFieldType.Number, incoming);
        await AddAsync(target, "Distance", CustomFieldType.Number, own);

        await MergeAsync();

        Assert.Equal(count == 1 ? ["Distance"] : ["Distance", "Distance (imported)"], await NamesAsync());
        var fields = await target.Library.CustomFields.GetAllAsync(cancellationToken: Token);
        Assert.Equal(own, fields[0].Field.Unit);
        Assert.Equal(count == 1 ? own : incoming, fields[^1].Field.Unit);
    }

    [Fact]
    public async Task FieldDeletedSince_ComesBackAsANewField_AndTheDeletionCanStillBeUndone()
    {
        var (from, to) = await PairAsync();
        var id = await AddAsync(source, "Event", CustomFieldType.Choice, null, "Trip");
        await SetAsync(source, from, id, await ChoiceAsync(source, id, "Trip"));
        await MergeAsync((from, to));
        var operation = new MetadataOperation(MetadataOperationKind.CustomFieldDelete);
        await target.Library.CustomFields.DeleteAsync(id, operation, cancellationToken: Token);

        await MergeAsync((from, to));

        var field = Assert.Single(await target.Library.CustomFields.GetAllAsync(cancellationToken: Token));
        Assert.NotEqual(id, field.Field.Id);
        Assert.Equal("Trip", (await GetAsync(to, "Event"))!.ChoiceName);

        var undone = await target.Library.CustomFields.UndoAsync(operation.Id, System.Globalization.CultureInfo.InvariantCulture, cancellationToken: Token);

        Assert.Equal(CustomFieldChangeStatus.Done, undone.Status);
        Assert.Equal(2, (await NamesAsync()).Length);
    }

    [Fact]
    public async Task ReviewMerge_AddsOnlyTheFieldsItsItemsUse()
    {
        var (from, to) = await PairAsync();
        await AddAsync(source, "Unused", CustomFieldType.Text);
        await SetAsync(source, from, await AddAsync(source, "Used", CustomFieldType.Text), CustomFieldValue.FromText("x"));
        await WriteAsync();

        await MergeWrittenAsync(new PackageMergeOptions { IncludeLibraryData = false }, (from, to));

        Assert.Equal(["Used"], await NamesAsync());
    }

    [Fact]
    public async Task UnreadableValuesAndNewerTypes_AreSkippedAndCounted()
    {
        var (from, to) = await PairAsync();
        await SetAsync(source, from, await AddAsync(source, "Stars", CustomFieldType.Rating), CustomFieldValue.FromRating(5));
        await SetAsync(source, from, await AddAsync(source, "Place", CustomFieldType.Text), CustomFieldValue.FromText("Rome"));
        await WriteAsync();
        PackageFile.Execute(PackagePath, "UPDATE custom_field_values SET value = '9' WHERE value = '5'; UPDATE custom_fields SET type = 'Map' WHERE name = 'Place'");

        var result = await MergeWrittenAsync((from, to));

        Assert.Equal(["Stars"], await NamesAsync());
        Assert.Empty((await target.Library.Metadata.GetAsync(to.Id, Token)).CustomValues);

        // The rating, the field of the unknown type and its value.
        Assert.Equal(3, result.SkippedRows);
    }

    [Fact]
    public async Task DefinitionsThatBreakTheRules_AreRepaired_AndJoinNextTime()
    {
        var (from, to) = await PairAsync();
        var place = await AddAsync(source, "Place", CustomFieldType.Text);
        var length = await AddAsync(source, "Length", CustomFieldType.Number, "km");
        var kind = await AddAsync(source, "Kind", CustomFieldType.Choice, null, "Good", "Bad");
        await SetAsync(source, from, place, CustomFieldValue.FromText("too long"));
        await SetAsync(source, from, length, CustomFieldValue.FromNumber(5));
        await SetAsync(source, from, kind, await ChoiceAsync(source, kind, "Bad"));
        await WriteAsync();
        PackageFile.Execute(
            PackagePath,
            "UPDATE custom_fields SET name = 'Pl,a:ce' WHERE name = 'Place'; UPDATE custom_fields SET name = 'title', unit = 'kilometres long' WHERE name = 'Length'; "
            + "UPDATE custom_field_choices SET name = 'Bad' || char(10) || 'line' WHERE name = 'Bad'; UPDATE custom_field_values SET value = printf('%.*c', 10001, 'x') WHERE value = 'too long'");
        var options = new PackageMergeOptions { IsBuiltInFieldName = name => name == "title" };

        var first = await MergeWrittenAsync(options, (from, to));
        var second = await MergeWrittenAsync(options, (from, to));

        Assert.Equal(["Place (imported)", "title (imported)", "Kind"], await NamesAsync());
        var fields = await target.Library.CustomFields.GetAllAsync(cancellationToken: Token);
        Assert.Equal("kilometres", fields[1].Field.Unit);
        Assert.Equal(["Good"], fields[2].Choices.Select(choice => choice.Name));
        Assert.Equal(5, Assert.Single((await target.Library.Metadata.GetAsync(to.Id, Token)).CustomValues).Value.Number);

        // The choice, its value and the long text.
        Assert.Equal((3, 3), (first.SkippedRows, second.SkippedRows));
        Assert.Equal((2, 0), (first.LibraryData.CustomFieldsRenamed, second.LibraryData.CustomFieldsAdded));
    }

    [Fact]
    public async Task ImportedField_ThatThePackageNamesItself_IsNotTakenByAnother()
    {
        var (from, to) = await PairAsync();
        await SetAsync(source, from, await AddAsync(source, "Event", CustomFieldType.Rating), CustomFieldValue.FromRating(1));
        await SetAsync(source, from, await AddAsync(source, "Event (imported)", CustomFieldType.Rating), CustomFieldValue.FromRating(2));
        await AddAsync(target, "Event", CustomFieldType.Text);
        await AddAsync(target, "Event (imported)", CustomFieldType.Rating);

        await MergeAsync((from, to));

        Assert.Equal(2, (await GetAsync(to, "Event (imported)"))!.Rating);
        Assert.Equal(1, (await GetAsync(to, "Event (imported 2)"))!.Rating);
    }

    [Fact]
    public async Task AddedValue_ReturnsAReviewedItemToReview_UnlessThePackageReviewedTheSame()
    {
        var (from, to) = await PairAsync(1, targetChange: item => item.MarkReviewed(ReviewOutcome.Accepted, T0));
        var (from2, to2) = await PairAsync(2, item => item.MarkReviewed(ReviewOutcome.Accepted, T0.AddDays(1)), item => item.MarkReviewed(ReviewOutcome.Accepted, T0));
        await SetAsync(source, from, await AddAsync(source, "Place", CustomFieldType.Text), CustomFieldValue.FromText("Rome"));
        var id = Assert.Single(await source.Library.CustomFields.GetAllAsync(cancellationToken: Token)).Field.Id;
        await SetAsync(source, from2, id, CustomFieldValue.FromText("Oslo"));

        await MergeAsync((from, to), (from2, to2));

        Assert.Equal(ReviewStatus.Unreviewed, (await target.Library.Items.GetAsync(to.Id, Token))!.ReviewStatus);
        Assert.Equal(ReviewStatus.Unreviewed, (await source.Library.Items.GetAsync(from.Id, Token))!.ReviewStatus);
        Assert.Equal((await source.Library.Items.GetAsync(from2.Id, Token))!.ReviewStatus, (await target.Library.Items.GetAsync(to2.Id, Token))!.ReviewStatus);
    }

    [Fact]
    public async Task SavedSearch_FiltersByTheLibrarysOwnFieldAndChoice()
    {
        var theirs = await AddAsync(source, "Event", CustomFieldType.Choice, null, "Wedding");
        var own = await AddAsync(target, "Event", CustomFieldType.Choice, null, "Wedding");
        var filters = FilterStateSerializer.Serialize(FilterState.Empty.Set(
            CustomFieldFilterId.Of(theirs, CustomFieldType.Choice),
            new MultiSelectValue([(await ChoiceAsync(source, theirs, "Wedding")).ChoiceId!.Value.ToString()])));
        await source.Library.SavedSearches.AddAsync(
            new SavedSearch(Id<SavedSearch>.New(), "Weddings", SavedSearchQuery.ForText(string.Empty, filters, SortMode.Date, true), source.Clock.Tick()), Token);
        await WriteAsync();

        await MergeWrittenAsync(new PackageMergeOptions { IncludeLibraryData = true, MapFilters = (json, ids) => PackageFilterMapper.Map(json, new PackageFolderMap([]), ids) });

        var expected = FilterState.Empty.Set(
            CustomFieldFilterId.Of(own, CustomFieldType.Choice),
            new MultiSelectValue([(await ChoiceAsync(target, own, "Wedding")).ChoiceId!.Value.ToString()]));
        Assert.Equal(FilterStateSerializer.Serialize(expected), Assert.Single(await target.Library.SavedSearches.GetAllAsync(Token)).Query.FiltersJson);
    }

    private static async Task<Id<CustomField>> AddAsync(LibraryTestBed bed, string name, CustomFieldType type, string? unit = null, params string[] choices)
    {
        var field = new CustomField { Id = Id<CustomField>.New(), Name = name, Type = type, Unit = unit, CreatedAt = T0 };
        await bed.Library.CustomFields.AddAsync(field, choices, Token);
        return field.Id;
    }

    private static async Task<CustomFieldValue> ChoiceAsync(LibraryTestBed bed, Id<CustomField> field, string name)
    {
        var choice = (await bed.Library.CustomFields.GetAllAsync(cancellationToken: Token)).Single(own => own.Field.Id == field).Choices.Single(own => own.Name == name);
        return CustomFieldValue.FromChoice(choice.Id, choice.Name);
    }

    private static Task SetAsync(LibraryTestBed bed, MediaItem item, Id<CustomField> field, CustomFieldValue value) =>
        bed.Library.Metadata.UpdateAsync(item.Id, metadata => metadata.SetCustomValue(field, value, T0), Token);

    private async Task<(MediaItem From, MediaItem To)> PairAsync(int number = 1, Action<MediaItem>? sourceChange = null, Action<MediaItem>? targetChange = null)
    {
        var from = source.NewItem(number);
        var to = target.NewItem(number);
        sourceChange?.Invoke(from);
        targetChange?.Invoke(to);
        await source.Library.Items.AddAsync(from, Token);
        await target.Library.Items.AddAsync(to, Token);
        return (from, to);
    }

    private async Task<CustomFieldValue?> GetAsync(MediaItem item, string field)
    {
        var id = (await target.Library.CustomFields.GetAllAsync(cancellationToken: Token)).Single(own => own.Field.Name == field).Field.Id;
        return (await target.Library.Metadata.GetAsync(item.Id, Token)).GetCustomValue(id);
    }

    private async Task<string[]> NamesAsync() => [.. (await target.Library.CustomFields.GetAllAsync(cancellationToken: Token)).Select(field => field.Field.Name)];

    private async Task<HashSet<Id<MediaItem>>> SearchAsync(string text) =>
        [.. (await target.Library.Search.FindKeywordMatchesAsync(new KeywordSearch([text], SearchFilter.None, KeywordFieldWeights.Default, SortMode.Relevance, false, 0, 1000), Token)).Matches.Select(match => match.ItemId)];

    private Task WriteAsync() => source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, PackagePath, cancellationToken: Token);

    private async Task<PackageMergeResult> MergeAsync(params (MediaItem From, MediaItem To)[] pairs)
    {
        await WriteAsync();
        return await MergeWrittenAsync(pairs);
    }

    private Task<PackageMergeResult> MergeWrittenAsync(params (MediaItem From, MediaItem To)[] pairs) => MergeWrittenAsync(null, pairs);

    private Task<PackageMergeResult> MergeWrittenAsync(PackageMergeOptions? options, params (MediaItem From, MediaItem To)[] pairs) =>
        target.Library.PackageMerger.MergeAsync(
            PackagePath,
            [.. pairs.Select(pair => new PackageMergePair(pair.From.Id.Value, pair.To.Id))],
            options,
            cancellationToken: Token);
}
