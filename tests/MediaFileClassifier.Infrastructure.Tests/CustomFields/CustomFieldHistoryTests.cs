using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomField;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomFieldChoice;

namespace MediaFileClassifier.Infrastructure.Tests.CustomFields;

/// <summary>
/// Custom fields in an item's history, and restoring their values (MFC-530).
/// </summary>
public sealed class CustomFieldHistoryTests : CustomFieldTestBase
{
    [Fact]
    public async Task Restore_OfACustomField_PutsTheValueBack()
    {
        var field = await CreateAsync("Event", CustomFieldType.Text);
        await SetAsync(Bed.Item, field, "Wedding");
        await SetAsync(Bed.Item, field, "Birthday");
        var entries = await EntriesAsync();

        var value = Assert.Single(entries[0].Values);
        Assert.Equal(("Event", "Wedding", "Birthday", false), (value.Custom!.Name, value.Custom.Before?.Text, value.Custom.After?.Text, value.Custom.IsDeleted));
        var target = HistoryRestoreTarget.Of(MetadataKey.OfCustomField(field.Value));
        var preview = await Bed.Open.MetadataHistory.PreviewRestoreAsync(Bed.Item.Id, entries[0].Operation.OperationId, target, Token);
        Assert.Equal(("Birthday", "Wedding"), (preview!.Values.Single().Custom?.Before?.Text, preview.Values.Single().Custom?.After?.Text));

        await Bed.Open.MetadataHistory.RestoreAsync(Bed.Item.Id, entries[0].Operation.OperationId, target, Token);
        Assert.Equal("Wedding", (await GetAsync(Bed.Item, field))!.Text);

        // The change before it had no value.
        await Bed.Open.MetadataHistory.RestoreAsync(Bed.Item.Id, entries[1].Operation.OperationId, target, Token);
        Assert.Null(await GetAsync(Bed.Item, field));
    }

    [Fact]
    public async Task DeletedChoicesAndFields_KeepTheirNames_AndCannotBeRestored()
    {
        var field = await CreateAsync("Place", CustomFieldType.Choice, "Beach", "Forest");
        var beach = await ChoiceAsync(field, "Beach");
        await SetAsync(Bed.Item, field, beach);
        await SetAsync(Bed.Item, field, await ChoiceAsync(field, "Forest"));
        await SendAsync(new DeleteCustomFieldChoiceCommand(beach.ChoiceId!.Value));

        var value = (await EntriesAsync())[0].Values.Single();
        Assert.Equal(("Beach", "Forest", HistoryRestoreState.ChoiceDeleted), (value.Custom!.Before?.ChoiceName, value.Custom.After?.ChoiceName, value.Restore));

        await SendAsync(new DeleteCustomFieldCommand(field));
        var entries = await EntriesAsync();
        Assert.Equal(MetadataOperationKind.CustomFieldDelete, entries[0].Operation.Kind);
        value = entries[0].Values.Single();
        Assert.Equal(("Place", true, "Forest", HistoryRestoreState.CustomFieldDeleted), (value.Custom!.Name, value.Custom.IsDeleted, value.Custom.Before?.ChoiceName, value.Restore));

        var preview = await Bed.Open.MetadataHistory.PreviewRestoreAsync(Bed.Item.Id, entries[0].Operation.OperationId, HistoryRestoreTarget.All, Token);
        Assert.Equal((0, 1), (preview!.Values.Count, preview.Unavailable));
        Assert.Empty((await Bed.Open.MetadataHistory.RestoreAsync(Bed.Item.Id, entries[0].Operation.OperationId, HistoryRestoreTarget.All, Token))!.Keys);
    }

    [Fact]
    public async Task Prune_RemovesDeletedFieldsAndChoices_AlsoOnesNoItemUsed_AndLeavesTheOthers()
    {
        Bed.Library.PrunesHistory = true;
        var kept = await CreateAsync("Place", CustomFieldType.Choice, "Beach", "Forest");
        await SetAsync(Bed.Item, kept, await ChoiceAsync(kept, "Beach"));
        await SendAsync(new DeleteCustomFieldChoiceCommand((await ChoiceAsync(kept, "Beach")).ChoiceId!.Value));
        await SetAsync(Bed.Item, kept, await ChoiceAsync(kept, "Forest"));
        var used = await CreateAsync("Event", CustomFieldType.Text);
        await SetAsync(Bed.Item, used, "Wedding");
        await SendAsync(new DeleteCustomFieldCommand(used));
        await SendAsync(new DeleteCustomFieldCommand(await CreateAsync("Unused", CustomFieldType.Text)));
        Assert.Equal(2, (await Fields.GetDeletedAsync(Token)).Count);

        await Bed.Open.MetadataHistory.PruneAsync(null, Token);

        Assert.Empty(await Fields.GetDeletedAsync(Token));
        Assert.Equal(["Forest"], (await FieldAsync(kept)).Choices.Select(choice => choice.Name));
        Assert.Equal("Forest", (await GetAsync(Bed.Item, kept))!.ChoiceName);
    }

    private async Task<IReadOnlyList<ItemHistoryEntry>> EntriesAsync() => (await Bed.Open.MetadataHistory.GetItemHistoryAsync(Bed.Item.Id, null, 50, Token)).Entries;
}
