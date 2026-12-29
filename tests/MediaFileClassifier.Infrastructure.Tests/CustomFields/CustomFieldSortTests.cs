using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomField;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomFieldChoice;
using MediaFileClassifier.UseCases.CustomFields.ReorderCustomFields;
using MediaFileClassifier.UseCases.CustomFields.UndoCustomFieldOperation;
using MediaFileClassifier.UseCases.CustomFields.UpdateCustomField;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Infrastructure.Tests.CustomFields;

/// <summary>
/// Tests for sorting by custom fields (E07-S06, MFC-1228): the query, and what the results do when the field changes.
/// </summary>
public sealed class CustomFieldSortTests : CustomFieldTestBase
{
    private SearchResultSource Source => Bed.Services.GetRequiredService<SearchResultSource>();

    private SortStatePersistence Persistence => Bed.Services.GetRequiredService<SortStatePersistence>();

    [Theory]
    [InlineData(CustomFieldType.Number)]
    [InlineData(CustomFieldType.Date)]
    [InlineData(CustomFieldType.Choice)]
    [InlineData(CustomFieldType.Rating)]
    public async Task EachType_SortsInBothDirections_WithEmptyItemsLast(CustomFieldType type)
    {
        // Zebra, Apple, Mango: the order of the list, not of the alphabet.
        var field = await CreateAsync("Field", type, type == CustomFieldType.Choice ? ["Zebra", "Apple", "Mango"] : []);
        var other = await CreateAsync("Other", CustomFieldType.Number);
        var values = type switch
        {
            CustomFieldType.Number => new[] { -2.5, 9, 10 }.Select(CustomFieldValue.FromNumber),
            CustomFieldType.Date => new[] { new DateOnly(1999, 12, 31), new DateOnly(2024, 1, 2), new DateOnly(2024, 11, 1) }.Select(CustomFieldValue.FromDate),
            CustomFieldType.Rating => new[] { 1, 3, 5 }.Select(CustomFieldValue.FromRating),
            _ => [await ChoiceAsync(field, "Zebra"), await ChoiceAsync(field, "Apple"), await ChoiceAsync(field, "Mango")],
        };
        var (low, middle, high) = (await Bed.AddItemAsync(2), await Bed.AddItemAsync(3), await Bed.AddItemAsync(4));
        foreach (var (item, value) in new[] { middle, high, low }.Zip([values.ElementAt(1), values.ElementAt(2), values.ElementAt(0)]))
        {
            await SetAsync(item, field, value);
        }

        // An item with a value of another field only is empty here.
        await SetAsync(Bed.Item, other, CustomFieldValue.FromNumber(7));

        Assert.Equal([low.Id, middle.Id, high.Id, Bed.Item.Id], await ListAsync(field, ascending: true));
        Assert.Equal([high.Id, middle.Id, low.Id, Bed.Item.Id], await ListAsync(field, ascending: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Paging_WithEqualValues_ShowsEveryItemOnce(bool ascending)
    {
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        for (var i = 2; i <= 30; i++)
        {
            var item = await Bed.AddItemAsync(i);
            if (i % 3 != 0)
            {
                await SetAsync(item, field, CustomFieldValue.FromRating(1 + (i % 2)));
            }
        }

        var whole = await ListAsync(field, ascending);
        var paged = new List<Id<MediaItem>>();
        for (var offset = 0; offset < 30; offset += 7)
        {
            paged.AddRange((await Bed.Open.Search.ListAsync(SearchFilter.None, SortMode.CustomField, ascending, offset, 7, null, field, Token)).Documents.Select(document => document.ItemId));
        }

        Assert.Equal(30, whole.Distinct().Count());
        Assert.Equal(whole, paged);
    }

    [Fact]
    public async Task FilterAndText_SortOnlyTheMatches()
    {
        var field = await CreateAsync("Distance", CustomFieldType.Number);
        var note = await CreateAsync("Note", CustomFieldType.Text);
        var (first, second, hidden) = (await Bed.AddItemAsync(2), await Bed.AddItemAsync(3), await Bed.AddItemAsync(4));
        foreach (var (item, number, text) in new[] { (first, 1, "harbour"), (second, 2, "harbour"), (hidden, 3, "station") })
        {
            await SetAsync(item, field, CustomFieldValue.FromNumber(number));
            await SetAsync(item, note, text);
        }

        var found = await Bed.Open.Search.FindKeywordMatchesAsync(
            new KeywordSearch(["harbour"], SearchFilter.None, KeywordFieldWeights.Default, SortMode.CustomField, false, 0, 10) { SortFieldId = field },
            Token);
        Assert.Equal([second.Id, first.Id], found.Matches.Select(match => match.ItemId));

        var filter = new SearchFilter { MediaTypes = [MediaType.Image] };
        var listed = await Bed.Open.Search.ListAsync(filter, SortMode.CustomField, true, 0, 10, null, field, Token);
        Assert.Equal([first.Id, second.Id, hidden.Id], listed.Documents.Select(document => document.ItemId).Take(3));
    }

    [Fact]
    public async Task DeletedChoice_CountsAsEmpty()
    {
        var field = await CreateAsync("Event", CustomFieldType.Choice, "Wedding", "Birthday");
        var (wedding, birthday) = (await Bed.AddItemAsync(2), await Bed.AddItemAsync(3));
        await SetAsync(wedding, field, await ChoiceAsync(field, "Wedding"));
        await SetAsync(birthday, field, await ChoiceAsync(field, "Birthday"));

        var choice = (await FieldAsync(field)).Choices.Single(choice => choice.Name == "Wedding");
        Assert.Null((await SendAsync(new DeleteCustomFieldChoiceCommand(choice.Id))).Error);

        Assert.Equal(birthday.Id, (await ListAsync(field, ascending: true))[0]);
    }

    [Fact]
    public async Task DeletedField_GivesTheDefaultOrder_AndUndoBringsTheSortBack()
    {
        var field = await CreateAsync("Distance", CustomFieldType.Number);
        await Persistence.LoadFieldsAsync();
        var sort = SortChoice.Natural(Assert.Single(Source.SortFields));
        Source.SetSort(sort);
        Assert.Equal(sort, Source.Sort);

        var deleted = await SendAsync(new DeleteCustomFieldCommand(field));

        Assert.Empty(Source.SortFields);
        Assert.Equal(SortChoice.BrowseDefault, Source.Sort);
        Assert.Equal(sort, Source.BrowseSort);
        Assert.Equal(sort, Source.Capture().Sort);

        Assert.Null((await SendAsync(new UndoCustomFieldOperationCommand(deleted.OperationId!.Value))).Error);
        Assert.Equal(sort, Source.Sort);
    }

    [Fact]
    public async Task FieldChangedToText_GivesTheDefaultOrder()
    {
        var field = await CreateAsync("Distance", CustomFieldType.Number);
        await Persistence.LoadFieldsAsync();
        Source.SetSort(SortChoice.Natural(Assert.Single(Source.SortFields)));
        var definition = await FieldAsync(field);

        Assert.Null((await SendAsync(Change(definition, "Distance", CustomFieldType.Text))).Error);

        Assert.Equal(SortChoice.BrowseDefault, Source.Sort);
        Assert.Empty(Source.SortFields);
    }

    [Fact]
    public async Task EditedValue_MovesTheItem_WhileSortedByTheField()
    {
        var field = await CreateAsync("Distance", CustomFieldType.Number);
        var second = await Bed.AddItemAsync(2);
        await SetAsync(Bed.Item, field, CustomFieldValue.FromNumber(1));
        await SetAsync(second, field, CustomFieldValue.FromNumber(2));
        await Persistence.LoadFieldsAsync();
        Source.SetSort(SortChoice.Natural(Assert.Single(Source.SortFields)));
        Assert.Equal([second.Id, Bed.Item.Id], await ShownAsync());

        await SetAsync(Bed.Item, field, CustomFieldValue.FromNumber(3));
        Assert.Equal([Bed.Item.Id, second.Id], await ShownAsync());

        // Without its value the item goes last, in either direction.
        await SetAsync(Bed.Item, field, (CustomFieldValue?)null);
        Assert.Equal([second.Id, Bed.Item.Id], await ShownAsync());
        Source.SetSort(Source.Sort with { Descending = false });
        Assert.Equal([second.Id, Bed.Item.Id], await ShownAsync());
    }

    [Fact]
    public async Task RenamedAndMovedFields_UpdateTheMenu_WithoutListingAgain()
    {
        var first = await CreateAsync("First", CustomFieldType.Number);
        var second = await CreateAsync("Second", CustomFieldType.Date);
        await CreateAsync("Remark", CustomFieldType.Text);
        await Persistence.LoadFieldsAsync();
        Source.SetSort(SortChoice.Natural(Source.SortFields[0]));
        var (lists, menus) = (0, 0);
        Source.Changed += (_, _) => lists++;
        Source.SortFieldsChanged += (_, _) => menus++;

        await SendAsync(Change(await FieldAsync(first), "Renamed", CustomFieldType.Number));
        await SendAsync(new ReorderCustomFieldsCommand([.. (await Fields.GetAllAsync(cancellationToken: Token)).Select(field => field.Field.Id).OrderBy(id => id != second)]));

        Assert.Equal(["Second", "Renamed"], Source.SortFields.Select(field => field.Name));
        Assert.Equal((0, 2), (lists, menus));
        Assert.Equal(first, Source.Sort.FieldId);
    }

    private static UpdateCustomFieldCommand Change(CustomFieldDefinition definition, string name, CustomFieldType type) =>
        new(new CustomFieldUpdate(definition.Field.Id, name, type, null, []));

    // What the grid reads after an edit (MetadataChangeHandler).
    private async Task<List<Id<MediaItem>>> ShownAsync()
    {
        Source.OnCustomValuesChanged(Bed.Published.LastOrDefault()?.CustomFields ?? new HashSet<Id<CustomField>>());
        return [.. (await Source.GetPageAsync(0, 100, Token)).Select(item => item.Id)];
    }

    private async Task<List<Id<MediaItem>>> ListAsync(Id<CustomField> field, bool ascending) =>
        [.. (await Bed.Open.Search.ListAsync(SearchFilter.None, SortMode.CustomField, ascending, 0, 100, null, field, Token)).Documents.Select(document => document.ItemId)];
}
