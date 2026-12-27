using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.CustomFields;
using MediaFileClassifier.UseCases.CustomFields.CheckCustomFieldType;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomField;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomFieldChoice;
using MediaFileClassifier.UseCases.CustomFields.GetCustomFields;
using MediaFileClassifier.UseCases.CustomFields.ReorderCustomFields;
using MediaFileClassifier.UseCases.CustomFields.UndoCustomFieldOperation;
using MediaFileClassifier.UseCases.CustomFields.UpdateCustomField;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.UndoBulkEdit;
using MediaFileClassifier.UseCases.Metadata.UndoOperation;

namespace MediaFileClassifier.Infrastructure.Tests.CustomFields;

/// <summary>
/// Changes of a definition that rewrite values: type changes, deletions, and their undo.
/// </summary>
public sealed class CustomFieldRewriteTests : CustomFieldTestBase
{
    [Fact]
    public async Task ChangeType_WhenAValueDoesNotFit_NamesTheItems_AndChangesNothing()
    {
        var second = await Bed.AddItemAsync(2);
        var field = await CreateAsync("Distance", CustomFieldType.Text);
        await SetAsync(Bed.Item, field, "12.5");
        await SetAsync(second, field, "far");

        var check = await SendAsync(new CheckCustomFieldTypeQuery(field, CustomFieldType.Number));
        var result = await ChangeTypeAsync(field, CustomFieldType.Number);

        Assert.Equal((2, false), (check.ValueCount, check.Fits));
        Assert.Equal([second.Id], check.NotFitting);
        Assert.Equal(CustomFieldErrorCode.DoesNotFit, result.Error);
        Assert.Equal([second.Id], result.Check!.NotFitting);
        Assert.Equal(CustomFieldType.Text, (await FieldAsync(field)).Field.Type);
        Assert.Equal("12.5", (await GetAsync(Bed.Item, field))!.Text);
    }

    [Fact]
    public async Task ChangeType_TextToChoice_MakesTheChoices_AndUndoBringsBackTheSpelling()
    {
        var second = await Bed.AddItemAsync(2);
        var third = await Bed.AddItemAsync(3);
        var field = await CreateAsync("Event", CustomFieldType.Text);
        await SetAsync(Bed.Item, field, "wedding");
        await SetAsync(second, field, "Wedding");
        await SetAsync(third, field, "Birthday");

        var changed = await ChangeTypeAsync(field, CustomFieldType.Choice);

        Assert.Equal(3, changed.ChangedItems);
        Assert.Equal(2, (await FieldAsync(field)).Choices.Count);
        Assert.Equal(await GetAsync(Bed.Item, field), await GetAsync(second, field));
        Assert.Equal([third.Id], await SearchAsync("birthday"));

        var undone = await SendAsync(new UndoCustomFieldOperationCommand(changed.OperationId!.Value));

        Assert.Null(undone.Error);
        Assert.Equal(CustomFieldType.Text, (await FieldAsync(field)).Field.Type);
        Assert.Equal(["wedding", "Wedding", "Birthday"], [(await GetAsync(Bed.Item, field))!.Text!, (await GetAsync(second, field))!.Text!, (await GetAsync(third, field))!.Text!]);
    }

    [Fact]
    public async Task ChangeType_WithMoreThan200DifferentValues_IsRefused()
    {
        var field = await CreateAsync("Event", CustomFieldType.Text);
        for (var i = 0; i <= CustomFieldLimits.Choices; i++)
        {
            await SetAsync(await Bed.AddItemAsync(100 + i), field, $"Event {i}");
        }

        var result = await ChangeTypeAsync(field, CustomFieldType.Choice);

        Assert.Equal(CustomFieldErrorCode.DoesNotFit, result.Error);
        Assert.True(result.Check!.HasTooManyChoices);
        Assert.Empty((await FieldAsync(field)).Choices);
    }

    [Fact]
    public async Task ChangeType_ToChoice_CountsOnlyTheChoicesOfShownItems()
    {
        var removed = await Bed.AddItemAsync(2);
        var field = await CreateAsync("Place", CustomFieldType.Text);
        await SetAsync(Bed.Item, field, "Rome");
        await SetAsync(removed, field, "Oslo");
        removed.ChangeStatus(MediaItemStatus.Excluded, Bed.Library.Clock.Tick());
        await Bed.Open.Items.UpdateAsync(removed, Token);

        var check = await SendAsync(new CheckCustomFieldTypeQuery(field, CustomFieldType.Choice));
        await ChangeTypeAsync(field, CustomFieldType.Choice);

        Assert.Equal(1, check.ChoiceCount);
        Assert.Equal(["Oslo", "Rome"], (await FieldAsync(field)).Choices.Select(choice => choice.Name));
        Assert.Equal("Oslo", (await GetAsync(removed, field))!.ChoiceName);
    }

    [Fact]
    public async Task ChangeType_OfAChoiceFieldWithoutValues_CanBeUndone()
    {
        var field = await CreateAsync("Event", CustomFieldType.Choice, "Wedding", "Trip");

        var changed = await ChangeTypeAsync(field, CustomFieldType.Text);
        var undone = await SendAsync(new UndoCustomFieldOperationCommand(changed.OperationId!.Value));

        Assert.Null(undone.Error);
        Assert.Equal(CustomFieldType.Choice, (await FieldAsync(field)).Field.Type);
        Assert.Equal(["Wedding", "Trip"], (await FieldAsync(field)).Choices.Select(choice => choice.Name));
        Assert.Equal(0, Assert.Single(await Bed.Open.MetadataHistory.GetOperationsAsync([MetadataOperationKind.CustomFieldChange], 0, 10, Token)).ItemCount);
        Assert.Equal(CustomFieldErrorCode.NotFound, (await SendAsync(new UndoCustomFieldOperationCommand(changed.OperationId!.Value))).Error);
    }

    [Fact]
    public async Task UndoOfATypeChange_ReportsTheLostValueOfAnItemRemovedSince()
    {
        var removed = await Bed.AddItemAsync(2);
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        await SetAsync(Bed.Item, field, CustomFieldValue.FromRating(4));
        var changed = await ChangeTypeAsync(field, CustomFieldType.Number);
        await SetAsync(removed, field, CustomFieldValue.FromNumber(2.5));
        removed.ChangeStatus(MediaItemStatus.Excluded, Bed.Library.Clock.Tick());
        await Bed.Open.Items.UpdateAsync(removed, Token);

        var undone = await SendAsync(new UndoCustomFieldOperationCommand(changed.OperationId!.Value));

        Assert.Equal((null, 1), (undone.Error, undone.SkippedItems));
        Assert.Null(await GetAsync(removed, field));
        Assert.Equal(4, (await GetAsync(Bed.Item, field))!.Rating);
    }

    [Fact]
    public async Task Undo_PutsAChoiceAndAFieldBackInTheirPlace_AfterTheOthersMovedUp()
    {
        var first = await CreateAsync("First", CustomFieldType.Text);
        var field = await CreateAsync("Event", CustomFieldType.Choice, "A", "B", "C");
        var last = await CreateAsync("Last", CustomFieldType.Text);
        var deletedChoice = await SendAsync(new DeleteCustomFieldChoiceCommand((await ChoiceAsync(field, "B")).ChoiceId!.Value));
        var left = (await FieldAsync(field)).Choices.Select(choice => new CustomFieldChoiceUpdate(choice.Id, choice.Name)).ToList();
        await SendAsync(new UpdateCustomFieldCommand(new CustomFieldUpdate(field, "Event", CustomFieldType.Choice, null, left)));
        await SendAsync(new UndoCustomFieldOperationCommand(deletedChoice.OperationId!.Value));
        Assert.Equal(["A", "B", "C"], (await FieldAsync(field)).Choices.Select(choice => choice.Name));

        var deletedField = await SendAsync(new DeleteCustomFieldCommand(field));
        await SendAsync(new ReorderCustomFieldsCommand([first, last]));
        await SendAsync(new UndoCustomFieldOperationCommand(deletedField.OperationId!.Value));
        Assert.Equal(["First", "Event", "Last"], await NamesAsync());
    }

    [Fact]
    public async Task UndoOfADeletion_DropsTheBulkUndo_WhichWouldTakeTheValuesAwayAgain()
    {
        var field = await CreateAsync("Place", CustomFieldType.Text);
        await SetAsync(Bed.Item, field, "Rome");
        var deleted = await SendAsync(new DeleteCustomFieldCommand(field));
        await SendAsync(new EditMetadataCommand([Bed.Item.Id], [new MetadataEdit.AddTag("new")], true));

        await SendAsync(new UndoCustomFieldOperationCommand(deleted.OperationId!.Value));
        await SendAsync(new UndoBulkEditCommand());

        Assert.Equal("Rome", (await GetAsync(Bed.Item, field))?.Text);
    }

    [Fact]
    public async Task UndoOfATypeChange_ConvertsNewerValues_OrIsRefused()
    {
        var second = await Bed.AddItemAsync(2);
        var third = await Bed.AddItemAsync(3);
        var field = await CreateAsync("Stars", CustomFieldType.Rating);
        await SetAsync(Bed.Item, field, CustomFieldValue.FromRating(4));
        await SetAsync(third, field, CustomFieldValue.FromRating(1));
        var changed = await ChangeTypeAsync(field, CustomFieldType.Number, "pt");
        await SetAsync(second, field, CustomFieldValue.FromNumber(2.5));
        await SetAsync(third, field, null as CustomFieldValue);

        var refused = await SendAsync(new UndoCustomFieldOperationCommand(changed.OperationId!.Value));
        Assert.Equal(CustomFieldErrorCode.DoesNotFit, refused.Error);
        Assert.Equal([second.Id], refused.Check!.NotFitting);
        Assert.Equal((CustomFieldType.Number, "pt"), ((await FieldAsync(field)).Field.Type, (await FieldAsync(field)).Field.Unit));

        await SetAsync(second, field, CustomFieldValue.FromNumber(2));
        var undone = await SendAsync(new UndoCustomFieldOperationCommand(changed.OperationId!.Value));

        Assert.Equal((null, 1), (undone.Error, undone.SkippedItems));
        Assert.Null((await FieldAsync(field)).Field.Unit);
        Assert.Equal(4, (await GetAsync(Bed.Item, field))!.Rating);
        Assert.Equal(2, (await GetAsync(second, field))!.Rating);
        Assert.Null(await GetAsync(third, field));
    }

    [Fact]
    public async Task UndoOfATypeChange_FromChoice_BringsTheChoicesBack()
    {
        var field = await CreateAsync("Event", CustomFieldType.Choice, "Wedding", "Unused");
        var wedding = await ChoiceAsync(field, "Wedding");
        await SetAsync(Bed.Item, field, wedding);
        var changed = await ChangeTypeAsync(field, CustomFieldType.Text);
        Assert.Equal("Wedding", (await GetAsync(Bed.Item, field))!.Text);
        Assert.Empty((await FieldAsync(field)).Choices);

        var second = await Bed.AddItemAsync(2);
        await SetAsync(second, field, "Party");
        await SendAsync(new UndoCustomFieldOperationCommand(changed.OperationId!.Value));

        Assert.Equal(wedding, await GetAsync(Bed.Item, field));
        Assert.Equal(["Wedding", "Unused", "Party"], (await FieldAsync(field)).Choices.Select(choice => choice.Name));
        Assert.Equal("Party", (await GetAsync(second, field))!.ChoiceName);
    }

    [Fact]
    public async Task ChangeType_ClearsAValueThatDoesNotFit_OfAnItemRemovedFromTheLibrary()
    {
        var removed = await Bed.AddItemAsync(2);
        var field = await CreateAsync("Distance", CustomFieldType.Text);
        await SetAsync(Bed.Item, field, "12");
        await SetAsync(removed, field, "far");
        removed.ChangeStatus(MediaItemStatus.Excluded, Bed.Library.Clock.Tick());
        await Bed.Open.Items.UpdateAsync(removed, Token);

        var changed = await ChangeTypeAsync(field, CustomFieldType.Number);

        Assert.Null(changed.Error);
        Assert.Null(await GetAsync(removed, field));
        Assert.Equal(1, (await SendAsync(new GetCustomFieldsQuery(IncludeUsage: true))).Usage.Fields[field]);

        await SendAsync(new UndoCustomFieldOperationCommand(changed.OperationId!.Value));
        Assert.Equal("far", (await GetAsync(removed, field))!.Text);
    }

    [Fact]
    public async Task ChangeType_Cancelled_PutsEverythingBack()
    {
        var field = await CreateAsync("Source", CustomFieldType.Text);
        for (var i = 0; i < 150; i++)
        {
            await SetAsync(await Bed.AddItemAsync(100 + i), field, "1");
        }

        using var stop = new CancellationTokenSource();
        var progress = new CancelAtFirst(stop);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Bed.Sender.Send(
            new UpdateCustomFieldCommand(new CustomFieldUpdate(field, "Count", CustomFieldType.Number, null, []), progress), stop.Token));

        Assert.Equal(new CustomFieldProgress(100, 150), progress.Last);
        var kept = await FieldAsync(field);
        Assert.Equal(("Source", CustomFieldType.Text), (kept.Field.Name, kept.Field.Type));
        Assert.Equal(150, (await SearchAsync("1")).Count);
        Assert.Empty(await Bed.Open.MetadataHistory.GetOperationsAsync([MetadataOperationKind.CustomFieldChange], 0, 10, Token));
    }

    [Fact]
    public async Task Delete_RemovesTheValues_AndTheHistoryUndoBringsThemBack_AfterARestart()
    {
        var field = await CreateAsync("Event", CustomFieldType.Choice, "Wedding");
        var other = await CreateAsync("Source", CustomFieldType.Text);
        await SetAsync(Bed.Item, field, await ChoiceAsync(field, "Wedding"));
        await SetAsync(Bed.Item, other, "Phone");

        var deleted = await SendAsync(new DeleteCustomFieldCommand(field));

        Assert.Equal(1, deleted.ChangedItems);
        Assert.Equal(["Source"], await NamesAsync());
        Assert.Equal([other], (await Bed.GetAsync()).CustomValues.Select(value => value.FieldId));
        Assert.Empty(await SearchAsync("wedding"));
        Assert.Equal(1, (await Fields.GetDeletedAsync(Token)).Single().ItemCount);
        Assert.Equal(1, (await Bed.Open.MetadataHistory.PreviewUndoAsync(deleted.OperationId!.Value, Token)).RestoredItems);

        // The history sends the general command, which hands it on.
        var counts = await SendAsync(new UndoMetadataOperationCommand(deleted.OperationId!.Value));

        Assert.Equal((1, 0), (counts.RestoredItems, counts.SkippedItems));
        Assert.Equal("Wedding", (await GetAsync(Bed.Item, field))!.ChoiceName);
        Assert.Equal([Bed.Item.Id], await SearchAsync("wedding"));
        Assert.NotNull((await Bed.Open.MetadataHistory.GetOperationAsync(deleted.OperationId!.Value, Token))!.UndoneAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteChoice_RemovesOrReplacesIt_AndUndoSkipsItemsChangedSince(bool replace)
    {
        var second = await Bed.AddItemAsync(2);
        var field = await CreateAsync("Event", CustomFieldType.Choice, "Wedding", "Birthday", "Trip");
        var birthday = await ChoiceAsync(field, "Birthday");
        var wedding = await ChoiceAsync(field, "Wedding");
        await SetAsync(Bed.Item, field, birthday);
        await SetAsync(second, field, birthday);

        var deleted = await SendAsync(new DeleteCustomFieldChoiceCommand(birthday.ChoiceId!.Value, replace ? wedding.ChoiceId : null));

        Assert.Equal(2, deleted.ChangedItems);
        Assert.Equal(replace ? wedding : null, await GetAsync(Bed.Item, field));
        Assert.Equal(["Wedding", "Trip"], (await FieldAsync(field)).Choices.Select(choice => choice.Name));

        var trip = await ChoiceAsync(field, "Trip");
        await SetAsync(second, field, trip);
        var undone = await SendAsync(new UndoCustomFieldOperationCommand(deleted.OperationId!.Value));

        Assert.Equal((1, 1), (undone.ChangedItems, undone.SkippedItems));
        Assert.Equal(birthday, await GetAsync(Bed.Item, field));
        Assert.Equal(trip, await GetAsync(second, field));
        Assert.Equal(["Wedding", "Birthday", "Trip"], (await FieldAsync(field)).Choices.Select(choice => choice.Name));
    }

    [Fact]
    public async Task UndoOfAChoiceDeletion_WhenItsNameIsTaken_RestoresItUnderAnotherName()
    {
        var field = await CreateAsync("Event", CustomFieldType.Choice, "Wedding", "Trip");
        var trip = await ChoiceAsync(field, "Trip");
        await SetAsync(Bed.Item, field, trip);
        var deleted = await SendAsync(new DeleteCustomFieldChoiceCommand(trip.ChoiceId!.Value, null));
        await SendAsync(new EditMetadataCommand([(await Bed.AddItemAsync(2)).Id], [new MetadataEdit.SetCustomChoice(field, "trip")]));

        var undone = await SendAsync(new UndoCustomFieldOperationCommand(deleted.OperationId!.Value));

        Assert.Null(undone.Error);
        Assert.Equal(["trip", "Trip (restored)", "Wedding"], (await FieldAsync(field)).Choices.Select(choice => choice.Name).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal("Trip (restored)", (await GetAsync(Bed.Item, field))?.ChoiceName);
        Assert.Equal([Bed.Item.Id], await SearchAsync("restored"));
    }

    [Fact]
    public async Task UndoOfAChoiceDeletion_AfterATypeChange_IsRefused()
    {
        var field = await CreateAsync("Event", CustomFieldType.Choice, "Wedding");
        var deleted = await SendAsync(new DeleteCustomFieldChoiceCommand((await ChoiceAsync(field, "Wedding")).ChoiceId!.Value));
        await ChangeTypeAsync(field, CustomFieldType.Text);

        Assert.Equal(CustomFieldErrorCode.ChangedSince, (await SendAsync(new UndoCustomFieldOperationCommand(deleted.OperationId!.Value))).Error);
    }

    [Fact]
    public async Task RenameChoice_KeepsTheItems_LogsNothing_AndUpdatesTheSearch()
    {
        var field = await CreateAsync("Event", CustomFieldType.Choice, "Wedding");
        var wedding = await ChoiceAsync(field, "Wedding");
        await SetAsync(Bed.Item, field, wedding);

        await SendAsync(new UpdateCustomFieldCommand(new CustomFieldUpdate(field, "Event", CustomFieldType.Choice, null, [new(wedding.ChoiceId, "Marriage")])));

        Assert.Equal("Marriage", (await GetAsync(Bed.Item, field))!.ChoiceName);
        Assert.Equal([Bed.Item.Id], await SearchAsync("marriage"));
        Assert.Empty(await SearchAsync("wedding"));
        Assert.Empty(await Bed.Open.MetadataHistory.GetOperationsAsync([MetadataOperationKind.CustomFieldChange], 0, 10, Token));
    }

    private Task<CustomFieldResult> ChangeTypeAsync(Id<CustomField> field, CustomFieldType type, string? unit = null) =>
        SendAsync(new UpdateCustomFieldCommand(new CustomFieldUpdate(field, "Changed", type, unit, [])));

    private sealed class CancelAtFirst(CancellationTokenSource stop) : IProgress<CustomFieldProgress>
    {
        public CustomFieldProgress Last { get; private set; }

        public void Report(CustomFieldProgress value)
        {
            Last = value;
            stop.Cancel();
        }
    }
}
