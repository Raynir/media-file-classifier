using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomField;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.GetBulkMetadata;
using MediaFileClassifier.UseCases.Metadata.GetItemMetadata;
using MediaFileClassifier.UseCases.Metadata.UndoBulkEdit;
using MediaFileClassifier.UseCases.Metadata.UndoOperation;

namespace MediaFileClassifier.Infrastructure.Tests.CustomFields;

public sealed class CustomFieldValueTests : CustomFieldTestBase
{
    [Fact]
    public async Task Values_OfEveryType_AreStoredAndReadBack()
    {
        var choice = await CreateAsync("Event", CustomFieldType.Choice, "Wedding");
        var expected = new Dictionary<Id<CustomField>, CustomFieldValue>
        {
            [await CreateAsync("Source", CustomFieldType.Text)] = CustomFieldValue.FromText("Anna's phone\nsecond line"),
            [await CreateAsync("Distance", CustomFieldType.Number)] = CustomFieldValue.FromNumber(-12.5),
            [await CreateAsync("Taken over", CustomFieldType.Date)] = CustomFieldValue.FromDate(new DateOnly(2026, 12, 24)),
            [choice] = await ChoiceAsync(choice, "Wedding"),
            [await CreateAsync("Rating", CustomFieldType.Rating)] = CustomFieldValue.FromRating(4),
        };

        await SendAsync(new EditMetadataCommand([Bed.Item.Id], [.. expected.Select(pair => new MetadataEdit.SetCustomField(pair.Key, pair.Value))]));
        await Bed.Library.ReopenAsync();

        Assert.Equal(expected, (await Bed.GetAsync()).CustomValues.ToDictionary(value => value.FieldId, value => value.Value));
    }

    [Fact]
    public async Task Edit_IsPublishedLoggedAndUndone()
    {
        var field = await CreateAsync("Source", CustomFieldType.Text);
        await SetAsync(Bed.Item, field, "Phone");
        Bed.Published.Clear();
        var operation = new MetadataOperation(MetadataOperationKind.Edit);

        await SendAsync(new EditMetadataCommand([Bed.Item.Id], [new MetadataEdit.SetCustomField(field, CustomFieldValue.FromText("Camera"))], Operation: operation));

        var published = Assert.Single(Bed.Published);
        Assert.Equal(ItemMetadataChange.CustomFields, published.Change);
        Assert.Equal([field], published.CustomFields);
        Assert.Equal(1, (await SendAsync(new UndoMetadataOperationCommand(operation.Id))).RestoredItems);
        Assert.Equal("Phone", (await GetAsync(Bed.Item, field))!.Text);
    }

    [Fact]
    public async Task UndoOfAnEdit_AfterTheFieldWasDeleted_SkipsTheValue()
    {
        var field = await CreateAsync("Source", CustomFieldType.Text);
        await SetAsync(Bed.Item, field, "Phone");
        var operation = new MetadataOperation(MetadataOperationKind.Edit);
        await SendAsync(new EditMetadataCommand([Bed.Item.Id], [new MetadataEdit.SetCustomField(field, null)], Operation: operation));
        await SendAsync(new DeleteCustomFieldCommand(field));

        var counts = await SendAsync(new UndoMetadataOperationCommand(operation.Id));

        Assert.Equal((0, 1), (counts.RestoredItems, counts.SkippedItems));
        Assert.Empty((await Bed.GetAsync()).CustomValues);
    }

    [Fact]
    public async Task BulkEdit_CanBeUndone_AndBulkViewShowsSharedAndMixedValues()
    {
        var second = await Bed.AddItemAsync(2);
        var source = await CreateAsync("Source", CustomFieldType.Text);
        var stars = await CreateAsync("Stars", CustomFieldType.Rating);
        await SetAsync(Bed.Item, source, "Phone");
        await SendAsync(new EditMetadataCommand([Bed.Item.Id, second.Id], [new MetadataEdit.SetCustomField(stars, CustomFieldValue.FromRating(5))]));

        var view = await SendAsync(new GetBulkMetadataQuery([Bed.Item.Id, second.Id]));
        Assert.Equal(new BulkCustomFieldView(CustomFieldValue.FromRating(5), false, 2), view.CustomFields[stars]);
        Assert.Equal(new BulkCustomFieldView(null, true, 1), view.CustomFields[source]);

        await SendAsync(new EditMetadataCommand([Bed.Item.Id, second.Id], [new MetadataEdit.SetCustomField(source, CustomFieldValue.FromText("Camera"))], CaptureUndo: true));
        await SendAsync(new UndoBulkEditCommand());

        Assert.Equal("Phone", (await GetAsync(Bed.Item, source))!.Text);
        Assert.Null(await GetAsync(second, source));
    }

    [Fact]
    public async Task SessionUndo_AfterTheFieldWasDeleted_DoesNotBringTheValueBack()
    {
        var second = await Bed.AddItemAsync(2);
        var field = await CreateAsync("Source", CustomFieldType.Text);
        await SetAsync(Bed.Item, field, "Phone");
        await SendAsync(new EditMetadataCommand([Bed.Item.Id, second.Id], [new MetadataEdit.SetCustomField(field, CustomFieldValue.FromText("Camera"))], CaptureUndo: true));
        await SendAsync(new DeleteCustomFieldCommand(field));

        await SendAsync(new UndoBulkEditCommand());

        Assert.Empty((await Bed.GetAsync()).CustomValues);
    }

    [Fact]
    public async Task NewChoice_IsAddedWithTheEdit_AndAnExistingOneIsReused()
    {
        var field = await CreateAsync("Event", CustomFieldType.Choice, "Wedding");

        await SendAsync(new EditMetadataCommand([Bed.Item.Id], [new MetadataEdit.SetCustomChoice(field, " Holiday ")]));
        Assert.Equal("Holiday", (await GetAsync(Bed.Item, field))!.ChoiceName);

        await SendAsync(new EditMetadataCommand([Bed.Item.Id], [new MetadataEdit.SetCustomChoice(field, "WEDDING")]));
        Assert.Equal("Wedding", (await GetAsync(Bed.Item, field))!.ChoiceName);
        Assert.Equal(["Wedding", "Holiday"], (await FieldAsync(field)).Choices.Select(choice => choice.Name));
    }

    [Fact]
    public async Task WrongEdits_AreRefused_AndLeaveNoChoiceBehind()
    {
        var number = await CreateAsync("Distance", CustomFieldType.Number);
        var choice = await CreateAsync("Event", CustomFieldType.Choice);
        var text = await CreateAsync("Source", CustomFieldType.Text);

        async Task<MetadataValidationCode?> Edit(params MetadataEdit[] edits) => (await SendAsync(new EditMetadataCommand([Bed.Item.Id], edits))).Error?.Code;

        Assert.Equal(MetadataValidationCode.WrongValueKind, await Edit(new MetadataEdit.SetCustomChoice(choice, "New"), new MetadataEdit.SetCustomField(number, CustomFieldValue.FromText("12"))));
        Assert.Equal(MetadataValidationCode.CustomFieldMissing, await Edit(new MetadataEdit.SetCustomField(Id<CustomField>.New(), null)));
        Assert.Equal(MetadataValidationCode.CustomFieldMissing, await Edit(new MetadataEdit.SetCustomField(choice, CustomFieldValue.FromChoice(Id<CustomFieldChoice>.New()))));
        Assert.Equal(MetadataValidationCode.ChoiceInvalid, await Edit(new MetadataEdit.SetCustomChoice(choice, " ")));
        Assert.Equal(MetadataValidationCode.TextTooLong, await Edit(new MetadataEdit.SetCustomField(text, CustomFieldValue.FromText(new string('x', 10_001)))));
        Assert.Empty((await Bed.GetAsync()).CustomValues);
        Assert.Empty((await FieldAsync(choice)).Choices);
    }

    [Fact]
    public async Task Search_FindsTextsAndChoices_ButNotNumbers()
    {
        var source = await CreateAsync("Source", CustomFieldType.Text);
        var event1 = await CreateAsync("Event", CustomFieldType.Choice, "Wedding");
        var distance = await CreateAsync("Distance", CustomFieldType.Number);
        await SetAsync(Bed.Item, source, "Grandmother's heirloom");
        await SetAsync(Bed.Item, event1, await ChoiceAsync(event1, "Wedding"));
        await SetAsync(Bed.Item, distance, CustomFieldValue.FromNumber(4242));

        Assert.Equal([Bed.Item.Id], await SearchAsync("heirloom"));
        Assert.Equal([Bed.Item.Id], await SearchAsync("wedding"));
        Assert.Empty(await SearchAsync("4242"));

        await SetAsync(Bed.Item, source, null as CustomFieldValue);
        Assert.Empty(await SearchAsync("heirloom"));
    }

    [Fact]
    public async Task ItemMetadataView_HasTheValues()
    {
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        await SetAsync(Bed.Item, field, CustomFieldValue.FromRating(3));

        Assert.Equal(3, (await SendAsync(new GetItemMetadataQuery(Bed.Item.Id)))!.CustomValues[field].Rating);
    }
}
